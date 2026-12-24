using System;
using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Ast;
using AdocNet.Avalonia;
using AdocNet.Converters.Pdf;
using AdocNet.Layout;
using AdocNet.Layout.Builders;
using Ascolotl.App.Views.Assist;
using Ascolotl.App.Services;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Editing.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.ViewModels;
using Ascolotl.Export;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Ascolotl.Core.Resources;

namespace Ascolotl.App.Views;

public partial class PreviewView : UserControl
{
    private DocumentViewModel? _doc;
    private MainWindowViewModel? _mainVm;

    // Last sync position — re-applied after each content update so the preview
    // doesn't jump to the top when a debounced re-render replaces the content.
    private int _lastSyncLine;
    private double _lastSyncFrac;
    private double _lastSyncToEnd;
    private bool _restoreTopLine; // a tab just shown: back to its TopLine after its first layout
    private int _lastSyncTotal;

    // (sourceLine → Y in preview content) — built after each render by walking
    // the Layout's flat BlockLayout list in lockstep with the rendered panel's
    // children. For TableLayout blocks we additionally drill into the rendered
    // Grid and add one marker per row, so scrolling within a long table
    // tracks row-by-row. Null when not yet built; sync scroll falls back to
    // ratio-based in that case.
    private SortedList<int, double>? _lineMap;
    private Control? _renderedRoot;
    // AST-line → editor-line translation for the current document, accounting
    // for include:: expansion. Rebuilt with the line map; consulted by both
    // the line-map builder and click-to-source (inline hit-test).
    private int[] _astToEditor = Array.Empty<int>();

    // Bare renderer (WrapInScrollViewer=false) gives us the content panel
    // directly. IncrementalAvaloniaRenderer nests its output one section deep,
    // which collapses the line map to one marker per top-level AST child, so
    // re-renders reuse unchanged block visuals here instead (TryReuseBlocks).
    private static readonly AvaloniaRenderer _avaloniaRenderer = new() { WrapInScrollViewer = false, StemRenderer = Ascolotl.Export.Formulas.Renderer };
    // The look when no style is active.
    private static readonly AvaloniaRenderTheme _builtInTheme = PreviewStyle.LightTheme();
    // The same on the dark page.
    private static readonly AvaloniaRenderTheme _builtInDarkTheme = PreviewStyle.DarkTheme();
    private static readonly LayoutBuilder _layoutBuilder = new();

    // Page preview: shares the block renderer; A4 geometry mirrors the PDF
    // export's default page setup (595×842 pt) exactly, via points→DIPs.
    private static readonly PagedAvaloniaRenderer _pagedRenderer = new(_avaloniaRenderer);
    // Page Preview lays pages out off the UI thread; a render started later
    // supersedes one still running (its result is dropped).
    private int _renderGeneration;
    // Authoritative 1:1 map of each rendered top-level block visual to its
    // BlockLayout (whose .Source is the ABSOLUTE document source range).
    // Built by rendering block-by-block via AvaloniaRenderer.Render(BlockLayout),
    // which guarantees one visual per layout block — no positional drift.
    private List<(Control Vis, BlockLayout Block)> _blockMap = new();
    private int? _openOffsetOnLeaving; // a double-click in Page Preview: where in the source to open a block once the page edits again
    // What the shown block panel was built around; while a new render keeps it,
    // only the blocks that changed are rebuilt. Null when nothing reusable is shown.
    private PreviewFrame? _frame;
    // Lines the source moved by since a kept block visual was rendered: its
    // inlines still carry that render's absolute lines (see CurrentRange).
    private Dictionary<Control, int> _lineShift = new();
    // The panel child holding a committed in-place edit's frozen editor (the
    // editor itself, or the table around a cell editor) until the re-render,
    // which must rebuild that slot even if its block renders the same.
    private Control? _frozenEditSlot;
    // Guards a single subscription to the shared renderer's LinkClicked.
    private static bool _linkHandlerWired;
    // The view whose links open: the renderer is shared, its event is not per view.
    private static PreviewView? _linkView;

    // In-flight block-WYSIWYG edit: the rendered block visual has been
    // swapped for an in-place source editor. Null when not editing.
    // Live text: what is typed goes into the document at each pause, and the page is
    // updated around it. A box of source: the document and the page wait (_rebuildPending)
    // until it is applied or cancelled.
    private BlockEditState? _openEdit;

    private BlockEditState? _activeEdit
    {
        get => _openEdit;
        set
        {
            _openEdit = value;
            if (_mainVm is not null)
            {
                _mainVm.InPlaceEditOpen = value is not null;
                _mainVm.SourceBoxOpen = value is { Live: false };
            }
            if (value is null && _doc is not null) _doc.UnappliedEdit = null;
            if (value is null) _formatBar.IsVisible = false;
            ShowPageKeys();
        }
    }
    private bool _rebuildPending;

    // The source text the current panel's block map was rendered from. Its
    // ranges index that text, so gestures that splice the source refuse while
    // the document has moved on and the re-render is still pending.
    private string? _panelSource;

    // Page Preview: one page layout runs at a time; requests meanwhile
    // collapse into one rerun when it finishes.
    private bool _pageLayoutRunning;
    private bool _pageLayoutQueued;

    private Window? _window;

    // When a single click both commits the open edit AND lands on another
    // block, we queue that block here so the click opens it too.
    // If the commit changed the source it's consumed after the re-render
    // rebuilds the block map; if the commit was a no-op it's opened
    // immediately against the live map.
    private Reentry? _pendingReentry;

    /// <param name="Start">Where the block (for a cell, its table) starts in the source, to find it again after a render.</param>
    /// <param name="Row">The cell's row, and <paramref name="Cell"/> its place there; -1 for a whole block.</param>
    /// <param name="AtEnd">The caret goes to the block's end: an Up arrow came from below.</param>
    /// <param name="Caret">Where the caret goes: a place in the source, and how many characters of the page past it.</param>
    /// <param name="Around"><paramref name="Start"/> is the caret's place, anywhere in the block or cell to open.</param>
    private readonly record struct Reentry(int Start, int Row = -1, int Cell = -1, bool AtEnd = false, Place? Caret = null, bool Around = false);

    /// <summary>A place in a text of the page: where its run starts in the source and how many characters of the page past that,
    /// and, for a click, how many past the start of the text, of how many: an attribute moves what follows it in the source.</summary>
    private readonly record struct Place(int Offset, int Shown = 0, int InText = 0, int Length = -1);

    // Typed while a closed text waits for the page to be drawn: it goes to the block that opens then.
    private string _typedAhead = "";

    /// <summary>When set, the next block edit selects all its text so the first
    /// keystroke replaces it (used for the fresh "New paragraph." placeholder).</summary>
    private bool _selectAllOnNextEdit;

    /// <summary>A new paragraph about to open: the text before it, the text with it, and where it
    /// starts. Cancelling it goes back.</summary>
    private (string Before, string After, int At)? _newParagraph;
    // Fit Width: margin each side of the scaled page, the pane width the
    // current render was scaled for, and the resize debounce.
    private const double FitWidthGap = 12;
    private double _renderedViewportWidth;
    private readonly DispatcherTimer _fitWidthTimer;
    // Zoom gestures rescale live; the full re-render (sharp layout, line map,
    // scroll position) waits until the gesture pauses.
    private readonly DispatcherTimer _zoomSettleTimer;

    public PreviewView()
    {
        InitializeComponent();
        PreviewHost.Content = _pages;
        _pages.Children.Add(new Canvas { IsHitTestVisible = false, ZIndex = 1, Children = { _findLayer, _selectionBox, _outline } });
        InitFind();
        _outline.Bind(Border.BorderBrushProperty, this.GetResourceObservable("ForgeAccentBrush"));
        _selectionBox.Bind(Border.BackgroundProperty, this.GetResourceObservable("ForgeAccentBrush"));
        _pages.Children.Add(_spelling);
        _pages.Children.Add(_textSelection);
        Dress(_formatBar);
        var formats = new StackPanel { Orientation = Orientation.Horizontal };
        formats.Children.AddRange(Toolbar.TextButtons(command => _activeEdit?.Assist?.Format(command)));
        _formatBar.Child = formats;
        _pages.Children.Add(new Canvas { ZIndex = 2, Children = { _formatBar } });
        InitLink();
        InitPicture();
        InitHandles();
        InitProblems();
        _pages.Children.Add(_foldLayer);
        InitWriting();
        PreviewScroll.LayoutUpdated += (_, _) =>
        {
            PlaceOutline();
            PlaceFormatBar();
            PlaceLinkBar();
            PlacePicture();
            PlaceHandles();
            PlaceFolds();
            PlaceProblemMarks();
            PlaceProblemOutline();
            PlaceWriting();
            _spelling.Place(_renderedRoot, _activeEdit);
            _textSelection.Place();
        };
        DataContextChanged += OnDataContextChanged;

        // Hyperlink clicks (1.0.9): suppress the renderer's default
        // OS-shell navigation while editing — a stray click on a link in
        // the preview shouldn't yank the user into a browser. The
        // click-to-source handler still runs and moves the editor caret to
        // the link's source. In Read view the link opens; in Page Preview, which
        // can't be edited, a link within the document (a TOC line) does too. Wired once: the
        // renderer is shared/static, so multiple PreviewView instances must
        // not each add a handler.
        _linkView = this;
        if (!_linkHandlerWired)
        {
            _linkHandlerWired = true;
            _avaloniaRenderer.LinkClicked += (_, args) =>
            {
                args.Handled = true;
                if (_linkView is { } view && (view.Reading || view._mainVm?.PagePreview == true && args.Url.StartsWith('#')))
                    view.OpenLink(args.Url);
            };
        }

        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged += OnThemeChanged;

        // Reverse sync: when the user scrolls the preview, ask the host to
        // scroll the editor to the matching source line. The host (MainWindow)
        // owns the editor's ScrollViewer; we just publish a request.
        PreviewScroll.ScrollChanged += OnPreviewScrollChanged;

        // Fit Width follows the pane: re-render once a resize settles (the
        // line map must be rebuilt at the new scale, so no live transform tweak).
        _zoomSettleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _zoomSettleTimer.Tick += (_, _) =>
        {
            _zoomSettleTimer.Stop();
            if (_doc is not null)
                UpdatePreview(_doc);
        };

        _fitWidthTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _fitWidthTimer.Tick += (_, _) =>
        {
            _fitWidthTimer.Stop();
            if (_doc is not null && _mainVm?.PreviewFitWidth == true
                && Math.Abs(PreviewScroll.Viewport.Width - _renderedViewportWidth) > 1)
                UpdatePreview(_doc);
        };
        PreviewScroll.SizeChanged += (_, _) =>
        {
            if (_mainVm?.PreviewFitWidth == true)
            {
                _fitWidthTimer.Stop();
                _fitWidthTimer.Start();
            }
        };

        // Click-to-source + block-WYSIWYG gestures: pointer presses bubble up
        // through the rendered visual tree. handledEventsToo so clicks on
        // inner Borders/TextBlocks (which mark the event handled) still reach
        // us. Bubble only — registering for both Tunnel and Bubble fires the
        // handler twice per click. Attached to the ScrollViewer (not the
        // content host) so clicks in the empty area below a short document
        // also reach us — that's what lets "click anywhere outside" commit an
        // open block edit.
        PreviewScroll.AddHandler(InputElement.PointerPressedEvent,
            OnPreviewPointerPressed,
            RoutingStrategies.Bubble,
            handledEventsToo: true);
        // Typing on the pages of Page Preview goes back to the view that edits; the first letter is not kept.
        PreviewScroll.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (_mainVm?.PagePreview != true || Reading || e.Source is TextBox || string.IsNullOrWhiteSpace(e.Text)) return;
            _mainVm.PagePreview = false;
            e.Handled = true;
        });
        // Read view: the text selection follows the mouse while its button is down, scrolling at the edges.
        PreviewScroll.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (DragOn(e) || SizeOn(e)) return;
            var mouse = e.GetCurrentPoint(PreviewScroll);
            _pointer = mouse.Pointer.Type == PointerType.Touch || mouse.Properties.IsLeftButtonPressed ? null : mouse.Position;
            PlaceHandles();
            PlaceFolds();
            PreviewScroll.Cursor = !Reading && _mainVm?.PagePreview != true && CheckboxAt(e.Source as Visual, e) is not null ? BoxCursor : null;
            if (!_selectingText) return;
            _textSelection.Extend(e.GetPosition(_textSelection));
            ScrollAtEdge(e);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        PreviewScroll.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (DropDrag(e) || DropSize(e) || !_selectingText) return;
            _selectingText = false;
            e.Pointer.Capture(null);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        PreviewScroll.PointerCaptureLost += (_, _) => _selectingText = false; // another window took the mouse

        // Without a mouse: one block at a time takes the keyboard. The arrows move
        // between blocks, Enter edits one, Shift+F10 or the Menu key opens its menu.
        // Handled keys too: the scroll viewer takes Page Up/Down first.
        PreviewScroll.AddHandler(InputElement.KeyDownEvent, OnPageKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        // Before the press moves the keyboard, and before the key acts.
        PreviewScroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => _noOutline = true, RoutingStrategies.Tunnel);
        PreviewScroll.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!_noOutline || IsModifier(e.Key)) return;
            _noOutline = false;
            PlaceOutline();
        }, RoutingStrategies.Tunnel);
        // Shift+F10's menu opens as F10 is let go: let go in the menu, F10 would close it at once (it toggles menus).
        PreviewScroll.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key != Key.F10 || !_menuOnF10Up) return;
            _menuOnF10Up = false;
            OpenBlockMenu();
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // Tab or F6 gives the page the keyboard: it goes on to a block. A block or
        // editor removed by a re-render drops it: it comes back once the new blocks are in.
        PreviewScroll.GotFocus += (_, e) =>
        {
            PlaceOutline();
            if (e.Source != PreviewScroll || e.NavigationMethod == NavigationMethod.Pointer) return;
            if (e.NavigationMethod == NavigationMethod.Tab) { if (!Reading) FocusBlock(CurrentInView()); }
            else RefocusSoon();
        };
        PreviewScroll.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsKeyboardFocusWithinProperty) return;
            var outlined = _outline.IsVisible;
            ShowPageKeys();
            PlaceOutline();
            PlaceWriting();
            if (e.NewValue is false) RefocusSoon(outlined); // it checks, once settled, that the keyboard went nowhere
        };
    }

    /// <summary>A drag past the top or bottom of the view goes on there.</summary>
    private void ScrollAtEdge(PointerEventArgs e)
    {
        var y = e.GetPosition(PreviewScroll).Y;
        if (y < 0) PreviewScroll.LineUp();
        else if (y > PreviewScroll.Viewport.Height) PreviewScroll.LineDown();
    }

    private static readonly Cursor BoxCursor = new(StandardCursorType.Hand);

    // The block the keyboard is on, or returns to after an edit: an index into _blockMap.
    private int _current;

    /// <summary>The status bar lists the page's keys while it has the keyboard and no block is open;
    /// not in Page Preview, which only scrolls.</summary>
    private void ShowPageKeys()
    {
        if (_mainVm is not null)
            _mainVm.PageHasKeyboard = PreviewScroll.IsKeyboardFocusWithin && _openEdit is null && !_mainVm.PagePreview && !Reading;
    }

    private IInputElement? FocusedElement => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

    /// <summary>Puts the keyboard back on a block once the page's blocks have settled.</summary>
    /// <param name="outlined">The block it was on had its outline, which stays when the window is left.</param>
    private void RefocusSoon(bool outlined = false) => Dispatcher.UIThread.Post(() =>
    {
        if (_activeEdit is null && FocusedElement is var f && (f is null || f == PreviewScroll || f is Visual { IsEffectivelyVisible: false }))
            FocusPage(outline: !_noOutline && (outlined || TopLevel.GetTopLevel(this) is not WindowBase { IsActive: false }));
    }, DispatcherPriority.Background);

    /// <summary>Gives the page the keyboard, e.g. once the source it was in is hidden.</summary>
    public void FocusPage() => FocusPage(outline: true);

    /// <param name="outline">False when no key asked for it: the block shows its outline at the first one.</param>
    public void FocusPage(bool outline)
    {
        _noOutline = !outline; // kept for the blocks to come, when there are none yet
        // The block is in view already: the page stays where it is, also for a block taller than the view.
        if (Reading || !FocusBlock(CurrentInView(), bringIntoView: false, outline: outline)) // to read, the page itself: no block to edit
            PreviewScroll.Focus(NavigationMethod.Tab);
    }

    private bool Reading => _mainVm?.EditorMode == EditorMode.Read;

    /// <summary>Opens a web or mail link in the system's browser or mail program, and goes to an
    /// anchor in the page; any other link (a file, another program's scheme) stays shut.</summary>
    private void OpenLink(string url)
    {
        if (url.StartsWith('#'))
        {
            GoToAnchor(url[1..]);
            return;
        }
        if (WebLink(url) is not { } uri) return;
        if (LinkOpener is { } open) open(uri);
        else _ = TopLevel.GetTopLevel(this)?.Launcher.LaunchUriAsync(uri);
    }

    private static Uri? WebLink(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;

    /// <summary>Scrolls the section or block with this id (a TOC line's, a cross reference's) to the top of the page.</summary>
    private void GoToAnchor(string id)
    {
        if (_doc?.RenderedDocument is not { } document || Shown is not { } shown
            || WithId(document, id) is not { Source.IsNone: false } target) return;
        // Its first text on the page: inlines carry their source lines, in Page Preview too.
        var line = target.Source.Start.Line;
        var text = shown.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t =>
            t.Inlines?.Select(AvaloniaRenderer.GetSourceRange).FirstOrDefault(r => !r.IsNone) is { IsNone: false } range
            && CurrentRange(t, range).Start.Line >= line);
        if (text is not null) Reveal(BlockOf(text));
        if (text?.TranslatePoint(default, PreviewScroll) is { } at)
            PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, PreviewScroll.Offset.Y + at.Y);
    }

    /// <summary>False for a text from a file the document includes: where its first words come from, else its block.</summary>
    private bool WrittenHere(TextBlock text)
    {
        var range = text.Inlines?.Select(AvaloniaRenderer.GetSourceRange).FirstOrDefault(r => !r.IsNone);
        if (range is not { IsNone: false } && BlockOf(text) is >= 0 and var i) range = _blockMap[i].Block.Source;
        return range is not { IsNone: false } r || _astToEditor.Length == 0 // no map: no line to tell
            || IncludeExpansionMap.AstLineToEditor(_astToEditor, r.Start.Line - 1, fallback: -1) >= 0;
    }

    private static BlockNode? WithId(AstNode node, string id) => node is BlockNode { Id: var own } block && own == id
        ? block
        : node.Children.Select(child => WithId(child, id)).FirstOrDefault(found => found is not null);

    /// <summary>Opens links instead of the system's launcher (tests).</summary>
    internal Action<Uri>? LinkOpener { get; set; }

    /// <summary>Read view: the keys scroll, select and copy; Enter or F2 edits the first block in view, in WYSIWYG.</summary>
    private bool ReadingKey(KeyEventArgs e, KeyModifiers mods)
    {
        switch (e.Key, mods)
        {
            case (Key.Up, KeyModifiers.None): PreviewScroll.LineUp(); return true;
            case (Key.Down, KeyModifiers.None): PreviewScroll.LineDown(); return true;
            case (Key.Home, KeyModifiers.None or KeyModifiers.Control): PreviewScroll.ScrollToHome(); return true;
            case (Key.End, KeyModifiers.None or KeyModifiers.Control): PreviewScroll.ScrollToEnd(); return true;
            case (Key.Escape, KeyModifiers.None) when _textSelection.HasSelection: _textSelection.Clear(); return true;
            case (Key.Enter or Key.F2, KeyModifiers.None): return EditFromReading(_blockMap.FindIndex(b => InView(b.Vis))); // the first in view
        }
        if (Hotkey(e, ApplicationCommands.SelectAll))
        {
            _textSelection.SelectAll();
            return true;
        }
        return Hotkey(e, ApplicationCommands.Copy) && CopySelectedText();
    }

    /// <summary>Read view's selected text to the clipboard, as text and as HTML.</summary>
    private bool CopySelectedText()
    {
        if (!_textSelection.HasSelection) return false;
        SetClipboard(_textSelection.Text, () => _textSelection.Html);
        return true;
    }

    /// <summary>The page's tables, as grids: their cells are the grids' children.</summary>
    private IEnumerable<Grid> TableGrids() =>
        _blockMap.Where(b => b.Block is TableLayout).Select(b => b.Vis as Grid ?? FindDescendantGrid(b.Vis)).OfType<Grid>();

    /// <summary>Text for editors and Ascolotl itself, and its HTML for apps that paste formatted.</summary>
    private void SetClipboard(string text, Func<string> html)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var item = new DataTransferItem();
        item.SetText(text);
        try
        {
            item.Set(DataFormat.CreateBytesPlatformFormat(ClipboardHtml.PlatformFormat), ClipboardHtml.PlatformBytes(html()));
        }
        catch (Exception ex)
        {
            _mainVm?.LogError("Copying as HTML failed: the text alone goes", ex);
        }
        var transfer = new DataTransfer();
        transfer.Add(item);
        _ = clipboard.SetDataAsync(transfer);
    }

    /// <summary>From Read view to WYSIWYG, with block <paramref name="i"/> open (a table: its first cell).</summary>
    private bool EditFromReading(int i)
    {
        if (i < 0 || i >= _blockMap.Count || _mainVm is null) return false;
        var (vis, block) = _blockMap[i];
        // Opened first: the view's re-render then waits for the edit, as any does.
        if (!(block is TableLayout table ? EnterCellEditByIndex(vis, table, 0, 0) : EnterBlockEdit(vis, block))) return false;
        _mainVm.EditorMode = EditorMode.Wysiwyg;
        return true;
    }

    /// <summary>Read view's block menu: copy it, or edit it.</summary>
    private void ShowReadingMenu(Control vis)
    {
        int Index() => _blockMap.FindIndex(b => b.Vis == vis);
        new ContextMenu
        {
            ItemsSource = new List<Control>
            {
                Cmd(Strings.MenuCopy, () => { if (!CopySelectedText()) CopyBlocks(Index(), cut: false); }, ApplicationCommands.Copy.Gesture),
                Cmd(string.Format(Strings.MenuEditBlock, Strings.GestureEnter), () => EditFromReading(Index())),
            }.Concat(FoldItems(Index)).ToList(),
        }.Open(vis);
    }

    private bool InView(Control vis) =>
        vis.IsVisible && vis.TranslatePoint(default, PreviewScroll) is { } top && top.Y < PreviewScroll.Viewport.Height
        && vis.TranslatePoint(new Point(0, vis.Bounds.Height), PreviewScroll) is { Y: > 0 };

    /// <summary>The current block (the last one, when it was below that), or the first one in view once it has scrolled out of sight; -1 when none is.</summary>
    private int CurrentInView() =>
        Math.Min(_current, _blockMap.Count - 1) is >= 0 and var i && InView(_blockMap[i].Vis) ? i : _blockMap.FindIndex(b => InView(b.Vis));

    /// <summary>Puts the keyboard on block <paramref name="i"/>, named for screen readers. False when it can't take it.</summary>
    private bool FocusBlock(int i, bool bringIntoView = true, bool outline = true)
    {
        if (i < 0 || i >= _blockMap.Count || _mainVm?.PagePreview == true) return false;
        Reveal(i);
        var (vis, block) = _blockMap[i];
        _current = i;
        vis.Focusable = true;
        vis.IsTabStop = false; // the page is one Tab stop
        vis.FocusAdorner = null; // see PlaceOutline
        vis.Classes.Add(FocusBlockClass);
        Describe(vis, block);
        AutomationProperties.SetHelpText(vis, IsFolded(i) ? Strings.StatusSectionFolded : null);
        _noOutline = !outline;
        if (!vis.Focus(NavigationMethod.Directional)) return false;
        PlaceOutline(); // the press that took a picture gave it the keyboard already
        if (bringIntoView) vis.BringIntoView();
        return true;
    }

    private const string FocusBlockClass = "focus-block";

    // The block the keyboard is on is outlined clear of its text. The outline is drawn in the
    // page, under the scroll viewer's clip: a focus adorner is clipped to the block itself.
    private readonly Border _outline = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), IsVisible = false };

    // The keyboard came to the block by a click, as a document was opened or as the window was left: no outline until a key is pressed.
    private bool _noOutline;

    private void PlaceOutline()
    {
        if (!_noOutline && !Reading && PreviewScroll.IsKeyboardFocusWithin && FocusedElement is Control vis && vis.Classes.Contains(FocusBlockClass)
            && OnPages(vis) is { } box)
        {
            Canvas.SetLeft(_outline, box.X - 7);
            Canvas.SetTop(_outline, box.Y - 4);
            _outline.Width = box.Width + 14;
            _outline.Height = box.Height + 8;
            _outline.IsVisible = true;
        }
        else
            _outline.IsVisible = false;

        // Visibility set once: hiding then showing it again would lay the page out again, and again.
        var selected = false;
        if (Selection is var (first, last) && PreviewScroll.IsKeyboardFocusWithin)
        {
            Rect? all = null;
            for (var i = first; i <= last; i++)
                if (!IsHidden(i) && OnPages(_blockMap[i].Vis) is { } one) all = all?.Union(one) ?? one;
            if (all is { Width: > 0 } around)
            {
                Canvas.SetLeft(_selectionBox, around.X - 7);
                Canvas.SetTop(_selectionBox, around.Y - 4);
                _selectionBox.Width = around.Width + 14;
                _selectionBox.Height = around.Height + 8;
                selected = true;
            }
        }
        _selectionBox.IsVisible = selected;
        if (FindBar.IsVisible) PlaceFindMarks();
    }

    // Over the text selected in an open block: bold, italic, code and link, at hand.
    private readonly Border _formatBar = Bar();

    /// <summary>A small bar of tools over what they are for on the page.</summary>
    private static Border Bar() => new()
    {
        Height = 30, Padding = new Thickness(3), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), IsVisible = false,
    };

    private void Dress(Border bar)
    {
        bar.Bind(Border.BackgroundProperty, this.GetResourceObservable("ForgeBgSurfaceBrush"));
        bar.Bind(Border.BorderBrushProperty, this.GetResourceObservable("ForgeBorderBrush"));
    }

    /// <summary>A button of such a bar: it never takes the keyboard from the page.</summary>
    private static Button BarButton(string words, Action action)
    {
        var button = new Button { Classes = { "format-action" }, Focusable = false, Content = words };
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Puts the format bar above the selected text, or below it at the top of the view. Not over a new
    /// paragraph's own words or a snippet's field, selected to be typed over.</summary>
    private void PlaceFormatBar()
    {
        Point? at = null;
        if (_activeEdit is { Prose: true, Assist.IsActive: false, Editor: { SelectionLength: > 0 } editor } edit
            && !(edit.NewParagraph is not null && editor.Text == BlockSnippets.Paragraph))
            at = AtText(_formatBar, editor, editor.SelectionStart, editor.SelectionStart + editor.SelectionLength);
        Show(_formatBar, at);
    }

    /// <summary>Where <paramref name="bar"/> goes for the text from <paramref name="start"/> to <paramref name="end"/>: above it, or below at the top of the view.</summary>
    private Point? AtText(Border bar, TextEditor editor, int start, int end)
    {
        if (editor.TextArea.TextView is not { VisualLinesValid: true } view) return null;
        Point? On(int offset, VisualYPosition y) => view.TranslatePoint(
            view.GetVisualPosition(new TextViewPosition(editor.Document.GetLocation(offset)), y) - view.ScrollOffset, _pages);
        return On(start, VisualYPosition.LineTop) is { } above && On(end, VisualYPosition.LineBottom) is { } below
            ? new Point(Math.Max(0, Math.Min(above.X, _pages.Bounds.Width - bar.Bounds.Width)),
                above.Y - bar.Height - 6 is var top && top >= (PreviewScroll.TranslatePoint(default, _pages)?.Y ?? 0) ? top : below.Y + 6)
            : null;
    }

    /// <summary>Puts <paramref name="tool"/> there, or hides it when there is nowhere.</summary>
    private static void Show(Control tool, Point? at)
    {
        if (at is { } place)
        {
            Canvas.SetLeft(tool, place.X);
            Canvas.SetTop(tool, place.Y);
        }
        tool.IsVisible = at is not null;
    }

    // ── Find on the page ──────────────────────────────────────────────────
    // ponytail: the rendered text block by block: a match across two blocks isn't found.

    private readonly Canvas _findLayer = new();
    private readonly PageSpelling _spelling = new();
    private readonly PageSelection _textSelection = new(); // Read view's text selection
    private bool _selectingText; // the mouse button down, the selection following it
    private List<(TextBlock Text, int Start, int Length)> _findMatches = [];
    private int _findIndex = -1;
    private (Rect, Rect, List<(TextBlock, int, int)>, int) _findPlaced;

    private string? _replaced; // what a replacement did: told, and the next match brought into view, with the page drawn again

    private void InitFind()
    {
        foreach (var (box, name) in new[] { (FindBox, Strings.FindOnPage), (ReplaceBox, Strings.ReplaceWith) })
        {
            box.Watermark = name;
            AutomationProperties.SetName(box, name);
        }
        foreach (var (button, name) in new (Button, string)[] { (FindPreviousButton, Strings.FindPrevious), (FindNextButton, Strings.FindNext), (FindCloseButton, Strings.FindClose),
            (ReplaceToggle, Strings.ReplaceOnPage), (FindCaseButton, Strings.FindMatchCase), (FindWordButton, Strings.FindWholeWord) })
        {
            ToolTip.SetTip(button, name);
            AutomationProperties.SetName(button, name);
        }
        (ReplaceButton.Content, ReplaceAllButton.Content) = (Strings.ReplaceOne, Strings.ReplaceAll);
        (FindCaseButton.Content, FindWordButton.Content) = ("Aa", "|ab|"); // signs, the same in every language
        ReplaceButton.Click += (_, _) => Replace(all: false);
        ReplaceAllButton.Click += (_, _) => Replace(all: true);
        FindCaseButton.IsCheckedChanged += (_, _) => FindMatches(keepPlace: false);
        FindWordButton.IsCheckedChanged += (_, _) => FindMatches(keepPlace: false);
        ReplaceBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) CloseFind();
            else if (e.Key == Key.Enter) Replace(all: CommandKey.AsWritten(e.KeyModifiers).HasFlag(KeyModifiers.Control));
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        FindBox.TextChanged += (_, _) => FindMatches(keepPlace: false);
        FindPreviousButton.Click += (_, _) => FindStep(-1);
        FindNextButton.Click += (_, _) => FindStep(1);
        FindCloseButton.Click += (_, _) => CloseFind();
        FindBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) CloseFind();
            else if (e.Key is Key.Enter or Key.F3) FindStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // Ctrl+F or Ctrl+H anywhere on the page, an open block's editor included; F3 on to the next match.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Hotkey(e, ApplicationCommands.Replace)) OpenFind(replace: true);
            else if (e.Key == Key.F && CommandKey.AsWritten(e.KeyModifiers) == KeyModifiers.Control) OpenFind();
            else if (e.Key == Key.F3 && FindBar.IsVisible) FindStep(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            else return;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void OpenFind(bool replace = false)
    {
        if (_activeEdit is not null) CommitBlockEdit(); // an open block shows its source, not its text
        FindBar.IsVisible = true;
        if (replace) ReplaceToggle.IsChecked = CanReplace;
        // With the words to find already there, what is left to type is what to put in their place.
        var box = replace && CanReplace && FindBox.IsKeyboardFocusWithin && FindBox.Text is { Length: > 0 } ? ReplaceBox : FindBox;
        box.Focus();
        box.SelectAll();
        FindMatches(keepPlace: false);
    }

    /// <summary>Closes the bar; the keyboard goes to the block of the match last shown.</summary>
    private void CloseFind()
    {
        var shown = _findIndex >= 0 && _findIndex < _findMatches.Count ? _findMatches[_findIndex].Text : null;
        FindBar.IsVisible = false;
        _findMatches = [];
        _findIndex = -1;
        PlaceFindMarks();
        var block = shown is null ? -1 : _blockMap.FindIndex(b => shown.GetSelfAndVisualAncestors().Contains(b.Vis));
        if (!FocusBlock(block >= 0 ? block : CurrentInView())) PreviewScroll.Focus();
    }

    private bool CanReplace => !Reading && _mainVm?.PagePreview != true; // pages aren't edited

    /// <summary>Where <paramref name="query"/> occurs in <paramref name="text"/>.</summary>
    private IEnumerable<int> Occurrences(string query, string text)
    {
        var comparison = FindCaseButton.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        for (var i = text.IndexOf(query, comparison); i >= 0; i = text.IndexOf(query, i + query.Length, comparison))
            if (FindWordButton.IsChecked != true || !(InWord(i - 1) && InWord(i)) && !(InWord(i + query.Length - 1) && InWord(i + query.Length)))
                yield return i;

        bool InWord(int i) => i >= 0 && i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_');
    }

    /// <summary>Every place the find text occurs in the rendered text. The current one:
    /// the first in view, or after a re-render the same number as before.</summary>
    private void FindMatches(bool keepPlace)
    {
        ReplaceToggle.IsVisible = CanReplace; // the view may have changed
        if (!CanReplace) ReplaceToggle.IsChecked = false;
        var query = FindBar.IsVisible ? FindBox.Text ?? "" : "";
        var matches = new List<(TextBlock, int, int)>();
        var paged = _mainVm?.PagePreview == true;
        if (query.Length > 0 && (paged ? Shown : _renderedRoot) is { } root)
            foreach (var text in root.GetVisualDescendants().OfType<TextBlock>())
            {
                foreach (var i in Occurrences(query, PageSpelling.ShownText(text)))
                    if (!paged || OnItsPage(text, i, query.Length, root))
                        matches.Add((text, i, query.Length));
            }
        _findMatches = matches;
        _findIndex = matches.Count == 0 ? -1
            : keepPlace && _replaced is not null ? _findIndex % matches.Count // past the last one: round to the first
            : keepPlace ? Math.Clamp(_findIndex, 0, matches.Count - 1)
            : Math.Max(0, matches.FindIndex(m => m.Item1.IsEffectivelyVisible && m.Item1.TranslatePoint(default, PreviewScroll) is { Y: >= 0 }));
        ShowFindCount(query, tell: !keepPlace);
        PlaceFindMarks();
        if (!keepPlace) BringMatchIntoView();
        else if (_replaced is { } done)
            Dispatcher.UIThread.Post(() =>
            {
                BringMatchIntoView();
                if (_mainVm is not null) _mainVm.StatusText = done;
            }, DispatcherPriority.Background); // once the page is back in place
        _replaced = null;
    }

    /// <summary>A Page Preview match on the part of the page that shows it: a block cut by a page
    /// break is on both pages, each clipped to its own part.</summary>
    private static bool OnItsPage(TextBlock text, int start, int length, Visual root)
    {
        if (text.TextLayout.HitTestTextRange(start, length).FirstOrDefault() is not { Width: > 0 } range) return false;
        var center = range.Center + new Vector(text.Padding.Left, text.Padding.Top);
        foreach (var clip in text.GetVisualAncestors().TakeWhile(a => a != root).OfType<Control>().Where(c => c.ClipToBounds))
            if (text.TranslatePoint(center, clip) is not { } p || !new Rect(clip.Bounds.Size).Contains(p))
                return false;
        return true;
    }

    private void FindStep(int step)
    {
        if (_findMatches.Count == 0) return;
        _findIndex = (_findIndex + step + _findMatches.Count) % _findMatches.Count;
        ShowFindCount(FindBox.Text ?? "");
        PlaceFindMarks();
        BringMatchIntoView();
    }

    /// <summary>Puts the words of the second box in place of the current match, or of every one in one undo step.</summary>
    private void Replace(bool all)
    {
        if (_activeEdit is not null) CommitBlockEdit();
        if (_doc is null || _mainVm is null || _findIndex < 0 || _findIndex >= _findMatches.Count || !CanReplace || !PanelIsCurrent()) return;
        var (source, words) = (_doc.SourceText, ReplaceBox.Text ?? "");
        // Not the table of contents: it follows the headings.
        var written = (all ? _findMatches.Where(m => BlockOf(m.Text) >= 0) : [_findMatches[_findIndex]])
            .Select(m => Written(m.Text, m.Start, m.Length, remove: words.Length == 0) is var (at, to)
                ? (at, to, EndsAtBar(m.Text) ? BlockSourceEditing.CellEnd().Replace(words, @"\|") : words) : ((int Start, int End, string Words)?)null).ToList();
        var text = new StringBuilder(source);
        var (replaced, from) = (0, source.Length + 1);
        foreach (var (start, end, put) in written.OfType<(int Start, int End, string Words)>().OrderByDescending(p => p.Start))
        {
            if (end > from) continue;
            // At the start of a line, the space after the words goes with them: it would make the line a literal one.
            // Not the space of a match already replaced (end == from): what follows it now is another character.
            var space = words.Length == 0 && (start == 0 || source[start - 1] == '\n') && end < from && end < source.Length && source[end] == ' ' ? 1 : 0;
            text.Remove(start, end + space - start).Insert(start, put);
            (replaced, from) = (replaced + 1, start);
        }
        if (replaced == 0)
        {
            if (!all) FindStep(1);
            _mainVm.StatusText = Strings.StatusNotReplaced;
            return;
        }
        _replaced = replaced == written.Count ? string.Format(Strings.StatusReplaced, replaced)
            : string.Format(Strings.StatusReplacedSome, replaced, written.Count - replaced);
        _findIndex = all ? 0 : _findIndex + Occurrences(FindBox.Text ?? "", words).Count(); // not the words just put there
        _doc.SourceText = text.ToString();
        _mainVm.RequestRender(immediate: true);
    }

    /// <summary>Whether <paramref name="text"/> is in a table's cell that a <c>|</c> would end.</summary>
    private bool EndsAtBar(TextBlock text) => _doc is not null && BlockOf(text) is >= 0 and var i && _blockMap[i] is (var vis, TableLayout table)
        && (vis as Grid ?? FindDescendantGrid(vis)) is { } grid && FindGridDirectChild(grid, text) is not null
        && TryResolveCell(vis, table, text, default, out _, out var row, out var cell)
        && CellSlice(table, row, cell) is var (start, _) && BlockSourceEditing.EndsAtBar(_doc.SourceText, start, _doc.IsMarkdown);

    /// <summary>The place in the block map of the block that <paramref name="text"/> is in; -1 when it is in none.</summary>
    private int BlockOf(Visual text) =>
        text.GetSelfAndVisualAncestors().TakeWhile(a => a != _renderedRoot).LastOrDefault() is var vis ? _blockMap.FindIndex(b => b.Vis == vis) : -1;

    /// <summary>Where <paramref name="length"/> characters of the page, from <paramref name="start"/> on in <paramref name="text"/>, are
    /// written in the document. Null where they can't be changed there for themselves: part of an attribute's value, from an included file.</summary>
    /// <param name="remove">They go, so do the marks around them.</param>
    private (int Start, int End)? Written(TextBlock text, int start, int length, bool remove)
    {
        var i = BlockOf(text);
        if (_doc is null || i < 0 || SliceOf(_blockMap[i].Block) is null) return null;
        var (vis, block) = _blockMap[i];
        var (source, shown) = (_doc.SourceText, PageSpelling.ShownText(text));

        (int Start, int Length)? slice = null;
        IReadOnlyList<InlineLayout> inlines = [];
        var page = PageText.Of(block, vis, source, _doc.IsMarkdown, _astToEditor).FirstOrDefault(t => t.IsProse && t.Shown is { } on && IsAncestorOrSelf(on, text));
        if (page is not null) (slice, inlines) = ((page.Start, page.Length), page.Inlines);
        else if (block is TableLayout table && TryResolveCell(vis, table, text, default, out _, out var row, out var cell))
            (slice, inlines) = (CellSlice(table, row, cell), table.Rows[row].Cells[cell].Inlines);
        if (slice is var (at, size))
        {
            var words = source.Substring(at, size);
            var find = MarksOf(words, text, page);
            var marks = find(words, null);
            if (marks.Links.Count > 0 && marks.Known(inlines) is { } known) marks = find(words, known);
            if (marks.Written(words, shown, start, start + length, remove) is var (from, to)) return (at + from, at + to);
        }

        // Elsewhere, as in a description list: plain words, where their run is.
        if (PlaceOf(text, start) is { } place && place.Offset + place.Shown is var first && string.CompareOrdinal(source, first, shown, start, length) == 0)
            return (first, first + length);

        // Code and titles: whole lines of the source around there, but for what is before them, as the dot of a title or an indent in a list.
        var top = i > 0 && SliceOf(_blockMap[i - 1].Block) is (int s, int l) ? s + l : 0;
        var bottom = i + 1 < _blockMap.Count && SliceOf(_blockMap[i + 1].Block) is (int below, _) ? below : source.Length;
        if (bottom < top) return null;
        var lines = shown.ReplaceLineEndings("\n").Split('\n');
        var all = source[top..bottom].Split('\n');
        var tops = Enumerable.Range(0, Math.Max(0, all.Length - lines.Length + 1)).Where(at => !lines.Where((line, k) => !all[at + k].TrimEnd('\r').EndsWith(line, StringComparison.Ordinal)).Any()).ToList();
        if (tops is not [var only]) return null;
        var above = shown.AsSpan(0, start).Count('\n');
        var here = all[only + above].TrimEnd('\r');
        var found = top + all.Take(only + above).Sum(line => line.Length + 1) + here.Length - lines[above].Length + start - (shown.AsSpan(0, start).LastIndexOf('\n') + 1);
        return (found, found + length);
    }

    private void ShowFindCount(string query, bool tell = true)
    {
        FindCount.Text = _findMatches.Count > 0 ? string.Format(Strings.FindCount, _findIndex + 1, _findMatches.Count)
            : query.Length > 0 ? Strings.FindNoMatch : "";
        if (tell && _mainVm is not null && FindCount.Text.Length > 0) _mainVm.StatusText = FindCount.Text; // read out too
    }

    private void BringMatchIntoView()
    {
        if (_findIndex < 0 || _findIndex >= _findMatches.Count) return;
        var (text, start, length) = _findMatches[_findIndex];
        Reveal(BlockOf(text));
        if (text.TextLayout.HitTestTextRange(start, length).FirstOrDefault() is { Width: > 0 } r)
            text.BringIntoView(r.Translate(new Vector(text.Padding.Left, text.Padding.Top)).Inflate(24));
    }

    /// <summary>The matches marked over the text, the current one stronger. Marks are reused and only
    /// moved: adding or dropping one each layout pass would lay the page out again without end.</summary>
    private void PlaceFindMarks()
    {
        // Each layout pass calls this, each scroll step too: the marks move only with the page's size or the matches.
        var placed = (_pages.Bounds, _renderedRoot?.Bounds ?? default, _findMatches, _findIndex); // a zoom: the pages' size
        if (placed == _findPlaced) return;
        _findPlaced = placed;
        var marks = new List<(Rect Rect, bool Current)>();
        for (var m = 0; m < _findMatches.Count; m++)
        {
            var (text, start, length) = _findMatches[m];
            foreach (var range in text.TextLayout.HitTestTextRange(start, length))
                if (PageSpelling.On(text, range, _pages) is { } r)
                    marks.Add((r, m == _findIndex));
        }
        while (_findLayer.Children.Count > marks.Count) _findLayer.Children.RemoveAt(_findLayer.Children.Count - 1);
        while (_findLayer.Children.Count < marks.Count) _findLayer.Children.Add(new Border { CornerRadius = new CornerRadius(2) });
        this.TryFindResource("ForgeAccentBrush", ActualThemeVariant, out var accent);
        for (var k = 0; k < marks.Count; k++)
        {
            var (r, isCurrent) = marks[k];
            var mark = (Border)_findLayer.Children[k];
            Canvas.SetLeft(mark, r.X - 1);
            Canvas.SetTop(mark, r.Y);
            mark.Width = r.Width + 2;
            mark.Height = r.Height;
            mark.Background = accent as IBrush;
            mark.Opacity = isCurrent ? 0.45 : 0.18; // every match seen, the current one stronger
        }
    }

    // Blocks selected with Shift+↑/↓ or Ctrl+A run from _selectAnchor to _current; -1: none.
    private int _selectAnchor = -1;
    private readonly Border _selectionBox = new() { CornerRadius = new CornerRadius(4), Opacity = 0.15, IsVisible = false };

    private (int First, int Last)? Selection => _selectAnchor >= 0 && _selectAnchor < _blockMap.Count && _current < _blockMap.Count
        ? (Math.Min(_selectAnchor, _current), LastWith(Math.Max(_selectAnchor, _current))) : null;

    private void Select(int anchor)
    {
        _selectAnchor = anchor;
        PlaceOutline();
        if (Selection is var (first, last) && last > first && _mainVm is not null) // one: the block itself is announced
            _mainVm.StatusText = string.Format(Strings.StatusBlocksSelected, last - first + 1);
    }

    private void ClearSelection()
    {
        if (_selectAnchor < 0) return;
        _selectAnchor = -1;
        PlaceOutline();
    }

    /// <summary>The source of blocks <paramref name="first"/> to <paramref name="last"/>, with their title
    /// and attribute lines; null when one of the two comes from an included file.</summary>
    private (int Start, int Length)? Blocks(int first, int last) =>
        WholeBlock(first) is { } f && WholeBlock(last) is { } l && l.Start + l.Length >= f.Start
            ? (f.Start, l.Start + l.Length - f.Start) : null;

    private void MakeCurrent(Control vis)
    {
        if (_blockMap.FindIndex(b => b.Vis == vis) is not (>= 0 and var i)) return;
        Reveal(i);
        _current = i;
    }

    private static void Describe(Control vis, BlockLayout block)
    {
        AutomationProperties.SetName(vis, block is ImageLayout image ? image.Alt ?? string.Empty
            : string.Join(" ", vis.GetSelfAndVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Inlines is { Count: > 0 } inlines ? inlines.Text : t.Text)
                .Where(s => !string.IsNullOrWhiteSpace(s))));
        AutomationProperties.SetControlTypeOverride(vis, block is ImageLayout ? AutomationControlType.Image : AutomationControlType.Text);
        // A panel's peer is hidden from screen readers unless it says it is content.
        AutomationProperties.SetAccessibilityView(vis, AccessibilityView.Content);
        // AdocNet counts sections from 1 (==); for a reader the document title (=) is heading 1.
        if (block is HeadingLayout heading) AutomationProperties.SetHeadingLevel(vis, heading.Level + 1);
        else if (block is TitleLayout) AutomationProperties.SetHeadingLevel(vis, 1);
    }

    /// <summary>The key for a command as the editors take it: Ctrl+C on Windows and Linux, Cmd+C on a Mac.</summary>
    private static bool Hotkey(KeyEventArgs e, RoutedCommand command) => command.Gesture?.Matches(e) == true;

    private bool _menuOnF10Up;

    // The table cell the keyboard was last in, by block: a table's menu from the keyboard acts on it.
    private (int Block, int Row, int Cell)? _lastCell;

    /// <summary>The menu of the block the keyboard is on (or the insert menu), at the block: no pointer opened it.
    /// On a table, at the cell last edited there, or the first.</summary>
    private void OpenBlockMenu()
    {
        if (_mainVm?.PagePreview == true) return;
        if (CurrentInView() is var i and >= 0)
        {
            var (vis, block) = _blockMap[i];
            var cell = block is TableLayout table && _lastCell is { } c && c.Block == i ? CellControl(vis, table, c.Row, c.Cell) : null;
            ShowBlockContextMenu(vis, block, cell, (cell ?? vis).TranslatePoint(new Point(1, 1), PreviewScroll) ?? default, fromKeyboard: true);
        }
        else
            ShowInsertMenuAt(default);
    }

    /// <summary>The rendered cell at <paramref name="row"/>, <paramref name="cell"/>: the table grid holds the cells row after row.</summary>
    private static Control? CellControl(Control tableVis, TableLayout table, int row, int cell)
    {
        if (row >= table.Rows.Count || cell >= table.Rows[row].Cells.Count) return null;
        var flat = table.Rows.Take(row).Sum(r => r.Cells.Count) + cell;
        return (tableVis as Grid ?? FindDescendantGrid(tableVis))?.Children.ElementAtOrDefault(flat) as Control;
    }

    private static bool IsModifier(Key key) =>
        key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;

    private void OnPageKeyDown(object? sender, KeyEventArgs e)
    {
        // The page or one of its blocks: keys typed in the in-place editor are its own.
        var on = _blockMap.FindIndex(b => b.Vis == e.Source);
        if (e.Source != PreviewScroll && on < 0) return;
        if ((_drag is not null || _sizing is not null) && e.Key == Key.Escape)
        {
            EndDrag();
            EndSizing();
            e.Handled = true;
            return;
        }
        var mods = CommandKey.AsWritten(e.KeyModifiers); // Cmd on a Mac reads as the Ctrl the keys are written with
        if (_mainVm?.PagePreview == true && mods == KeyModifiers.None && e.Key is Key.Left or Key.Right)
        {
            if (e.Key == Key.Left) PreviewScroll.LineLeft(); else PreviewScroll.LineRight();
            e.Handled = true;
            return;
        }
        if (Reading)
        {
            if (!e.Handled) e.Handled = ReadingKey(e, mods); // the scroll viewer pages by itself
            return;
        }
        // Avalonia opens a menu on these keys only for an attached ContextMenu; the page builds one per block.
        if (e.Key == Key.Apps && mods == KeyModifiers.None || e.Key == Key.F10 && mods == KeyModifiers.Shift)
        {
            if (e.Key == Key.F10) _menuOnF10Up = true; // opened as F10 is let go
            else OpenBlockMenu();
            e.Handled = true;
            return;
        }
        if (e.Handled)
        {
            // The scroll viewer paged: the keyboard follows to a block still in view.
            if (e.Key is Key.PageUp or Key.PageDown && on >= 0)
                Dispatcher.UIThread.Post(() => { if (_activeEdit is null) FocusBlock(CurrentInView(), bringIntoView: false); },
                    DispatcherPriority.Background);
            return;
        }
        // Back out of the page: going back through the page itself would hand the keyboard to a block again.
        if (e.Key == Key.Tab && mods == KeyModifiers.Shift && on >= 0)
        {
            e.Handled = KeyboardNavigationHandler.GetNext(PreviewScroll, NavigationDirection.Previous)?.Focus(NavigationMethod.Tab) == true;
            return;
        }
        // Several blocks: Shift+↑/↓ widens the selection from the block the keyboard was on, Ctrl+A takes them all.
        if (on >= 0 && mods == KeyModifiers.Shift && e.Key is Key.Up or Key.Down)
        {
            if (_selectAnchor < 0) _selectAnchor = on;
            if (Beside(on, e.Key == Key.Up ? -1 : 1) is >= 0 and var to && to < _blockMap.Count) FocusBlock(to);
            Select(_selectAnchor);
            e.Handled = true;
            return;
        }
        if (on >= 0 && Hotkey(e, ApplicationCommands.SelectAll))
        {
            FocusBlock(Beside(_blockMap.Count, -1), bringIntoView: false);
            Select(0);
            e.Handled = true;
            return;
        }
        if (_selectAnchor >= 0 && e.Key == Key.Escape)
        {
            ClearSelection();
            e.Handled = true;
            return;
        }
        // Any other key ends the selection, but a modifier alone and those acting on it.
        if (!IsModifier(e.Key)
            && (e.Key, mods) is not ((Key.Up or Key.Down, KeyModifiers.Control | KeyModifiers.Shift) or (Key.D, KeyModifiers.Control | KeyModifiers.Alt)
                or (Key.Delete, KeyModifiers.None)) && !Hotkey(e, ApplicationCommands.Copy) && !Hotkey(e, ApplicationCommands.Cut))
            ClearSelection();
        if (e.Key is Key.Home or Key.End && mods is KeyModifiers.None or KeyModifiers.Control)
        {
            if (e.Key == Key.Home) PreviewScroll.ScrollToHome(); else PreviewScroll.ScrollToEnd();
            FocusBlock(e.Key == Key.Home ? 0 : Beside(_blockMap.Count, -1), bringIntoView: false);
            e.Handled = true;
            return;
        }
        // The block itself: moved, duplicated, deleted, or a new paragraph after it. Ctrl+Z undoes it.
        if (on >= 0 && (e.Key, mods) switch
            {
                (Key.Up or Key.Down, KeyModifiers.Control | KeyModifiers.Shift) => MovePast(on, e.Key == Key.Up ? -1 : 1),
                (Key.D, KeyModifiers.Control | KeyModifiers.Alt) => DuplicateBlock(on),
                (Key.Delete, KeyModifiers.None) => DeleteBlock(on),
                _ when Hotkey(e, ApplicationCommands.Copy) => CopyBlocks(on, cut: false),
                _ when Hotkey(e, ApplicationCommands.Cut) => CopyBlocks(on, cut: true),
                _ when Hotkey(e, ApplicationCommands.Paste) => PasteBlocks(on),
                _ when PastedFormats.TextOnly.Matches(e) => PasteBlocks(on, textOnly: true),
                (Key.N, KeyModifiers.Control | KeyModifiers.Shift) => NewParagraphAfter(on),
                (>= Key.D0 and <= Key.D6, KeyModifiers.Control | KeyModifiers.Shift) =>
                    TurnBlockInto(on, e.Key == Key.D0 ? BlockKind.Paragraph : BlockKind.Heading1 + (e.Key - Key.D1)),
                _ when IsTurnIntoKey(e) => ShowTurnIntoMenu(on),
                _ => (bool?)null,
            } is { } done)
        {
            _refocusCurrent = done;
            e.Handled = true;
            return;
        }
        if (mods != KeyModifiers.None) return;
        if (e.Key is Key.Left or Key.Right && on >= 0)
        {
            e.Handled = Fold(on, e.Key == Key.Left);
            return;
        }
        if (e.Key is Key.Up or Key.Down)
        {
            var step = e.Key == Key.Up ? -1 : 1;
            if (_blockMap.Count == 0) // Page Preview: no blocks, the arrows scroll
            {
                if (step < 0) PreviewScroll.LineUp(); else PreviewScroll.LineDown();
            }
            else if (on < 0 || !InView(_blockMap[on].Vis))
                FocusBlock(CurrentInView());
            else if (Beside(on, step) is >= 0 and var next && next < _blockMap.Count)
                FocusBlock(next);
            else if (step < 0) PreviewScroll.ScrollToHome(); // up to the title
            // Below the last block: the rest of it first, then a new paragraph.
            else if (_doc is null || _blockMap[on].Vis.TranslatePoint(new Point(0, _blockMap[on].Vis.Bounds.Height), PreviewScroll)
                     is { } bottom && bottom.Y > PreviewScroll.Viewport.Height + 1)
                PreviewScroll.ScrollToEnd();
            else OpenNewParagraph(_doc.SourceText.Length);
            e.Handled = true;
            return;
        }
        if (e.Key is Key.Enter or Key.F2 && _mainVm?.PagePreview == true && !Reading)
        {
            _mainVm.PagePreview = false;
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Enter or Key.F2) || _mainVm?.PagePreview == true) return;
        var hit = CurrentInView();
        if (hit < 0)
        {
            StartFreshParagraphEdit(); // all its text deleted or undone
            return;
        }
        var (vis, block) = _blockMap[hit];
        e.Handled = block is TableLayout table
            ? EnterCellEditByIndex(vis, table, 0, 0)
            : EnterBlockEdit(vis, block);
    }

    /// <summary>
    /// Raised when the user scrolled the preview manually — the host should
    /// scroll the editor so its first visible line matches. Continuous
    /// "follow the preview" semantics.
    /// </summary>
    public event Action<int, double>? SourceLineRequested;

    /// <summary>
    /// Raised when the user clicked on a rendered element in the preview.
    /// Carries (editorLine, column, clickViewportY), all resolved against the
    /// editor's own source: <c>editorLine</c> and <c>column</c> are 0-based
    /// editor coordinates (column is 0 when only line-level granularity was
    /// available), and <c>clickViewportY</c> is where the click landed in the
    /// preview viewport so the host can align that source line to the same
    /// on-screen row. When 1.0.9 inline source ranges resolve the click, the
    /// line+column are exact (the clicked word); otherwise they come from the
    /// block/table-row line map.
    /// </summary>
    public event Action<int, int, double>? SourceLineClicked;

    /// <summary>
    /// Suppress one round of SourceLineRequested events. Set by the host
    /// while it's syncing the preview from the editor, to prevent the
    /// preview's resulting ScrollChanged from bouncing right back.
    /// </summary>
    public bool SuppressReverseSync { get; set; }

    /// <summary>For a freshly created (empty) document edited in WYSIWYG mode:
    /// insert a placeholder paragraph and open it for editing (text selected, so
    /// the first keystroke replaces it). With <paramref name="typedText"/>, start the
    /// paragraph with what was typed and leave the caret after it. No-op if the
    /// document already has content.</summary>
    public void StartFreshParagraphEdit(string? typedText = null)
    {
        if (_doc is null || !string.IsNullOrWhiteSpace(_doc.SourceText)) return;

        // Queue the re-entry first, then make the change: the re-render
        // rebuilds the block map and ConsumeReentry opens the new paragraph.
        _selectAllOnNextEdit = typedText is null;
        _pendingReentry = new(0, AtEnd: typedText is not null);
        var text = typedText ?? BlockSnippets.Paragraph;
        _newParagraph = (_doc.SourceText, text, 0);
        _doc.SourceText = text;
        // Typing starts a document: render it now, so the editor takes the next key
        // instead of the empty screen waiting out the typing debounce.
        if (typedText is not null) _mainVm?.RequestRender(immediate: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged -= OnThemeChanged;
        if (_mainVm is not null)
        {
            _mainVm.PropertyChanged -= OnMainVmPropertyChanged;
            _mainVm.FlushPendingEdits = null;
            _mainVm.CancelPendingEdits = null;
            _mainVm.WritePageTyping = null;
            _mainVm.InPlaceEditOpen = false;
            _mainVm.SourceBoxOpen = false;
            _mainVm.PageHasKeyboard = false;
        }
        _window = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        _mainVm = _window?.DataContext as MainWindowViewModel;
        if (_mainVm is not null)
        {
            _mainVm.PropertyChanged += OnMainVmPropertyChanged;
            // Saving and closing must see the open in-place edit's text.
            _mainVm.FlushPendingEdits = () =>
            {
                if (_activeEdit is { Live: true }) WriteTyping();
                else CommitBlockEdit();
            };
            _mainVm.CancelPendingEdits = () => CancelBlockEdit();
            _mainVm.WritePageTyping = WriteTyping;
        }
    }

    private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.CurrentProblem) or nameof(MainWindowViewModel.IsProblemOpen))
        {
            _outlineDismissed = null;
            PlaceProblemOutline();
        }
        if (e.PropertyName is nameof(MainWindowViewModel.PagePreview) or nameof(MainWindowViewModel.EditorMode)) ShowPageKeys();
        if (e.PropertyName is nameof(MainWindowViewModel.FocusMode) or nameof(MainWindowViewModel.TypewriterMode) or nameof(MainWindowViewModel.EditorMode))
        {
            PlaceWriting();
            CentreCaret();
        }
        if (e.PropertyName == nameof(MainWindowViewModel.EditorMode))
        {
            PlaceOutline(); // no edit outline to read
            if (!Reading) _textSelection.Reset(null, [], null); // text is selected only to read
            // A view where the page isn't edited, Read or Source: an open block applies and closes, as on a click away.
            if (_activeEdit is not null && _mainVm?.EditorMode is EditorMode.Read or EditorMode.Source) CommitBlockEdit();
        }
        // The pages aren't edited: an open block applies and closes now, so the pages show at once.
        if (e.PropertyName == nameof(MainWindowViewModel.PagePreview) && _mainVm?.PagePreview == true)
        {
            var closed = _activeEdit is not null;
            if (closed) CommitBlockEdit();
            // The pages are laid out from the render: when the closed block moved the text on, render now and show them once, not twice.
            if (closed && _doc is { RenderedSource: var drawn } stale && drawn != stale.SourceText)
            {
                _mainVm.RequestRender(immediate: true);
                return;
            }
        }
        if (e.PropertyName is nameof(MainWindowViewModel.PagePreview)
                or nameof(MainWindowViewModel.StylePath)
                or nameof(MainWindowViewModel.PreviewFitWidth)
            && _doc is not null)
        {
            UpdatePreview(_doc);
            if (e.PropertyName == nameof(MainWindowViewModel.PagePreview) && _mainVm?.PagePreview == false && _openOffsetOnLeaving is not null)
                Dispatcher.UIThread.Post(OpenBlockLeftOn, DispatcherPriority.Background);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        // Re-render preview so the AdocNet.Avalonia control picks up the new
        // ActualThemeVariant from its parent.
        if (_doc is not null)
            UpdatePreview(_doc);
    }

    private static bool IsDarkTheme =>
        Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        // An open in-place edit belongs to the outgoing document: commit it
        // there before switching, rather than dropping the typed text.
        // (Cleared first: neither a re-entry nor a rebuild applies to it.)
        _pendingReentry = null;
        _rebuildPending = false;
        CommitBlockEdit();

        if (_doc is not null)
        {
            _doc.PropertyChanged -= OnDocPropertyChanged;
            KeepShownPage(_doc);
        }

        _doc = DataContext as DocumentViewModel;
        _current = 0; // the outgoing document's block: this one starts at its first block in view
        _selectAnchor = -1;

        if (_doc is not null)
        {
            _doc.PropertyChanged += OnDocPropertyChanged;
            _restoreTopLine = true;
            UpdatePreview(_doc);
        }
    }

    private void OnDocPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_doc is null) return;

        if (e.PropertyName is nameof(DocumentViewModel.RenderedDocument)
            or nameof(DocumentViewModel.RenderError)
            or nameof(DocumentViewModel.LastRenderSucceeded))
        {
            UpdatePreview(_doc, reuseBlocks: true);
        }
        else if (e.PropertyName == nameof(DocumentViewModel.SourceText))
        {
            if (_activeEdit is { Live: true } open && open.Source != _doc.SourceText)
            {
                TakeOutsideChange(open);
                TakeCursor();
            }
        }
        else if (e.PropertyName == nameof(DocumentViewModel.ZoomLevel))
        {
            if (Shown is LayoutTransformControl host && _mainVm?.PreviewFitWidth != true)
            {
                var zoom = _doc.ZoomLevel / 100.0;
                host.LayoutTransform = new ScaleTransform(zoom, zoom);
            }
            _zoomSettleTimer.Stop();
            _zoomSettleTimer.Start();
        }
    }

    /// <param name="reuseBlocks">A new render of the shown document: keep the
    /// visuals of blocks that did not change. Other callers changed how the
    /// preview looks, so they rebuild it all.</param>
    private void UpdatePreview(DocumentViewModel doc, bool reuseBlocks = false)
    {
        // Every call supersedes a page layout still running, early returns included.
        var generation = ++_renderGeneration;

        // Rebuilding would discard the open box and what was typed in it: not before it is
        // applied or cancelled. Live text goes on in the new page, once that can hold it.
        if (_activeEdit is { } held && !CanGoOn(held, doc))
        {
            _rebuildPending = true;
            return;
        }
        _rebuildPending = false;
        var shownSource = _panelSource;
        _panelSource = null;
        var shownFrame = _frame;
        _frame = null; // set again only once a block panel is shown

        if (!doc.LastRenderSucceeded && doc.RenderError is not null)
        {
            Shown = null;
            StatusOverlay.IsVisible = true;
            StatusText.Text = doc.RenderError;
            return;
        }

        StatusOverlay.IsVisible = false;

        if (doc.RenderedDocument is null)
        {
            Shown = null;
            return;
        }

        try
        {
            // Build the layout, then render it BLOCK-BY-BLOCK via 1.0.9's
            // Render(BlockLayout) entry point. Each call returns exactly one
            // visual, so we get an authoritative 1:1 mapping from visual to
            // BlockLayout (whose .Source is the absolute document range). This
            // replaces the whole-document Render(layout) + positional pairing,
            // which drifted whenever a block emitted ≠1 visual and produced a
            // non-monotonic line map.
            var layout = _layoutBuilder.Build(doc.RenderedDocument);

            // The active style re-themes the renderer (shared, so set it on
            // every render: another document may carry its own :pdf-theme:).
            var docDir = doc.BaseDirectory ?? Directory.GetCurrentDirectory();
            var style = PreviewStyle.Load(_mainVm?.StylePath, doc.RenderedDocument.Attributes, docDir);
            // The dark look on the dark page; Page Preview's pages are paper, light in every theme.
            var darkPage = IsDarkTheme && _mainVm?.PagePreview != true;
            _avaloniaRenderer.Theme = style is not null ? PreviewStyle.ThemeFor(style, darkPage)
                : darkPage ? _builtInDarkTheme : _builtInTheme;
            // Relative images load from the document's folder.
            _avaloniaRenderer.BaseDirectory = doc.BaseDirectory;
            // Print-like page preview: flow the blocks into fixed A4 pages
            // (mirroring the PDF export's default geometry) via AdocNet
            // 1.0.22's PagedAvaloniaRenderer. This is a *reading* mode — the
            // block map and line map aren't built, so WYSIWYG gestures are
            // inert (guarded at the pointer handler) and scroll-sync degrades
            // to its ratio fallback. The title always shows, matching what
            // the exported PDF prints.
            if (_mainVm?.PagePreview == true)
            {
                RenderPagePreview(doc, layout, style ?? new PdfRenderOptions(), generation);
                return;
            }

            PreviewScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled; // text wraps in the pane
            // Not on the pages above: the PDF doesn't print it.
            var blocks = new List<BlockLayout>();
            if (doc.IsMarkdown && FrontMatterLayout.Of(doc.RenderedSource ?? "") is { } frontMatter) blocks.Add(frontMatter);
            // Gated on the "Show Title & TOC" toggle. (The TOC itself is dropped upstream by omitting
            // the toc parse attribute.) The app's own documents always show theirs.
            var showTitleAndToc = (_mainVm?.ShowTitleAndToc ?? true) || doc.IsShipped;
            var wantsTitlePage = style is not null && TitlePageLayout.Wanted(doc.RenderedDocument);
            var titleLine = showTitleAndToc && !wantsTitlePage
                ? TitleLayout.Of(layout, doc.RenderedSource ?? "", doc.IsMarkdown, doc.LineOrigins) : null;
            if (titleLine is not null) blocks.Add(titleLine);
            if (blocks.Count > 0) layout = new DocumentLayout(layout.Title, [.. blocks, .. layout.Children]);

            var frame = new PreviewFrame(doc, doc.BaseDirectory, _avaloniaRenderer.Theme, style, showTitleAndToc,
                HeaderKey(doc.RenderedDocument, withTitle: titleLine is null),
                _mainVm?.PreviewFitWidth == true ? Math.Round(PreviewScroll.Viewport.Width) : 0);
            if (Reused()) return;
            if (_activeEdit is { } open)
            {
                // What was typed made the text another block, or the page is built anew: the text opens again in it, at the caret.
                var caret = open.Start + AsInDocument(open.Editor.Text[..open.Editor.CaretOffset]).Length;
                var lines = IncludeExpansionMap.FromLineOrigins(doc.LineOrigins);
                if (!layout.Children.Any(b => Holds(b, caret, doc.SourceText, lines)))
                {
                    (_frame, _panelSource, _rebuildPending) = (shownFrame, shownSource, true); // emptied, say: no block to open yet
                    return;
                }
                Close(open);
                Freeze(open);
                _pendingReentry = new(caret, Around: true);
                if (Reused()) return;
            }

            bool Reused()
            {
                if (!reuseBlocks || frame != shownFrame) return false;
                (Control, double)? keep = _activeEdit is { } text && TopInView(text.Host) is { } at ? (text.Host, at) : null;
                if (!TryReuseBlocks(layout, style)) return false;
                _frame = frame;
                _panelSource = doc.RenderedSource;
                MapAfterNextLayout(keep);
                return true;
            }
            if (!reuseBlocks && TakeKeptPage(doc, frame))
            {
                MapAfterNextLayout(); // rebuilds the line map and include offsets from the document
                return;
            }

            var panel = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var blockMap = new List<(Control, BlockLayout)>();

            // A styled document that asks for a title page gets the theme's
            // title sheet above the body, as the PDF prints it; otherwise the
            // title is one heading line, like the PDF without a title page.
            var titlePage = showTitleAndToc && wantsTitlePage
                ? PreviewTitlePage.Build(style!, doc.RenderedDocument, darkPage)
                : null;
            // A title with no line of its own to edit (it's in an included file, or a front matter key) is shown, but is no block.
            if (titleLine is null && titlePage is null && showTitleAndToc && !string.IsNullOrWhiteSpace(layout.Title))
                panel.Children.Add(new TitleLayout(layout.Title).Render(_avaloniaRenderer.Theme, TitleGap(style)));

            foreach (var block in layout.Children)
            {
                var vis = RenderBlock(block, style);
                if (vis is null) continue;
                if (block is FrontMatterLayout) panel.Children.Insert(0, vis); // above the title, as in the file
                else panel.Children.Add(vis);
                blockMap.Add((vis, block));
            }
            _blockMap = blockMap;
            _lineShift = new();
            _frozenEditSlot = null;
            _panelSource = doc.RenderedSource;
            _spelling.InvalidateTextCache();
            _textSelection.InvalidateTextCache();

            // Bottom-spacer so the last block doesn't sit flush against the
            // viewport edge at maximum scroll. Grows the panel's DesiredSize
            // directly, which (unlike ScrollViewer padding) counts toward the
            // scroll extent — so the last line stays reachable.
            panel.Children.Add(new Border { Height = 32 });

            // Reading-grade column: cap the content width and centre it so the
            // preview reads like a page rather than full-bleed prose. The block
            // visuals are still measured relative to PreviewScroll (via
            // TranslatePoint), so scroll-sync / line-map and the bottom-fit
            // (which runs on the StackPanel via _renderedRoot) are unaffected.
            var content = new Border
            {
                MaxWidth = 860, // as wide whatever the text, so that it stays in place while it is typed
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Child = panel,
            };
            if (style is not null)
            {
                // Show the styled document as a page: the theme's text width
                // (so lines break as in the PDF), on paper, or a dark page in the dark theme.
                var dip = PreviewStyle.DipPerPoint;
                content.MaxWidth = style.PageWidth * dip;
                content.Padding = new Thickness(style.MarginLeft * dip, 24, style.MarginRight * dip, 0);
                content.Background = darkPage ? new SolidColorBrush(PreviewStyle.DarkPaper) : Brushes.White;
                PageEdge(content);
                TextElement.SetForeground(content, darkPage ? new SolidColorBrush(PreviewStyle.DarkInk) : Brushes.Black);
                TextElement.SetFontSize(content, style.FontSize * dip);
            }
            // The title sheet is its own page, like the PDF's page 1.
            Shown = Zoomed(
                titlePage is null ? content
                    : new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 16, Children = { PageEdge(new Border { Child = titlePage }), content } },
                content.MaxWidth, doc);
            _renderedRoot = panel;

            InvalidateMeasureAll(content);
            content.UpdateLayout();
            _frame = frame;

            MapAfterNextLayout();
        }
        catch (Exception ex)
        {
            if (_activeEdit is { } lost) Close(lost); // the page goes, and the open text with it: the document has what was typed
            Shown = null;
            StatusOverlay.IsVisible = true;
            StatusText.Text = string.Format(Strings.StatusPreviewRenderFailed, ex.Message);
        }
    }

    // Recently shown tabs keep their built page, so switching back skips rebuilding it:
    // seconds for a long document. The kept pages stay in the tree, hidden beside the
    // shown one: attaching a page again re-measures all its text, showing it doesn't.
    // ponytail: up to three pages of controls are held; building only the visible
    // blocks (virtualizing) is the real fix.
    private readonly List<KeptPage> _keptPages = [];
    private readonly Grid _pages = new();
    private Control? _shown;

    /// <summary>The page in view; any other page in <see cref="_pages"/> is a kept one, hidden.</summary>
    private Control? Shown
    {
        get => _shown;
        set
        {
            if (_shown is not null && _shown != value)
            {
                if (_keptPages.Exists(p => p.Content == _shown)) _shown.IsVisible = false;
                else _pages.Children.Remove(_shown);
            }
            _shown = value;
            if (value is null) return;
            if (!_pages.Children.Contains(value)) _pages.Children.Add(value);
            value.IsVisible = true;
        }
    }

    private void Forget(KeptPage page)
    {
        _keptPages.Remove(page);
        if (page.Content != _shown) _pages.Children.Remove(page.Content);
    }

    private sealed record KeptPage(DocumentViewModel Doc, Control Content, Control? Root,
        List<(Control Vis, BlockLayout Block)> BlockMap, Dictionary<Control, int> LineShift, PreviewFrame Frame, string? Source);

    /// <summary>Holds on to the page shown for <paramref name="doc"/>, which is being switched away from.</summary>
    private void KeepShownPage(DocumentViewModel doc)
    {
        foreach (var stale in _keptPages.FindAll(p => p.Doc == doc || _mainVm?.Documents.Contains(p.Doc) == false))
            Forget(stale);
        // A block panel only (not Page Preview), and not one waiting for an applied edit's re-render.
        if (_shown is null || _frame is null || _panelSource is null || _frozenEditSlot is not null) return;
        _keptPages.Add(new(doc, _shown, _renderedRoot, _blockMap, _lineShift, _frame, _panelSource));
        if (_keptPages.Count > 3) Forget(_keptPages[0]);
    }

    /// <summary>Shows the page kept for <paramref name="doc"/> when it still matches what would be built.</summary>
    private bool TakeKeptPage(DocumentViewModel doc, PreviewFrame frame)
    {
        if (_keptPages.Find(p => p.Doc == doc) is not { } page) return false;
        if (page.Frame != frame || page.Source != doc.RenderedSource)
        {
            Forget(page);
            return false;
        }
        _keptPages.Remove(page);
        Shown = page.Content;
        _renderedRoot = page.Root;
        _blockMap = page.BlockMap;
        _lineShift = page.LineShift;
        _frozenEditSlot = null;
        _frame = frame;
        _panelSource = page.Source;
        return true;
    }

    /// <summary>What the block panel's surroundings depend on: while a render
    /// keeps all of it, only its blocks need updating.</summary>
    private sealed record PreviewFrame(DocumentViewModel Doc, string? Folder, AvaloniaRenderTheme Theme, PdfRenderOptions? Style,
        bool ShowTitleAndToc, string Header, double FitViewportWidth);

    // Stamped from the clock on every parse; they must not force a full rebuild.
    private static readonly HashSet<string> ClockAttributes = new(StringComparer.Ordinal)
    {
        "docyear", "docdate", "doctime", "docdatetime",
        "localyear", "localdate", "localtime", "localdatetime",
    };

    /// <summary>The title and attributes, which feed the title line, the title page and the style. Without the
    /// title where that line is a block of its own (<see cref="TitleLayout"/>), updated like the others.</summary>
    private static string HeaderKey(DocumentNode document, bool withTitle)
        => string.Join("\n", document.Attributes
            .Where(a => !ClockAttributes.Contains(a.Key) && (withTitle || a.Key != "doctitle"))
            .OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => $"{a.Key}={a.Value}")
            .Prepend(withTitle ? document.Title ?? string.Empty : string.Empty));

    /// <summary>
    /// Updates the shown block panel to <paramref name="layout"/> in place:
    /// the unchanged blocks before and after the edit keep their visuals (and so
    /// skip rendering, styling and measuring), only the ones between are
    /// rebuilt. The text open on the page stays in place among them. False when
    /// the shown panel can't be patched, or that text is no longer the same block.
    /// </summary>
    private bool TryReuseBlocks(DocumentLayout layout, PdfRenderOptions? style)
    {
        if (_renderedRoot is not StackPanel panel || _blockMap.Count == 0)
            return false;
        var old = _blockMap;
        var blocks = layout.Children;
        // The panel holds the block visuals, then a bottom spacer; a title that is no block comes first.
        var lead = panel.Children.Count - old.Count - 1;
        // The same title moved to an included file, or back from one: a block no more, or now one.
        if (lead < 0 || old.Any(b => b.Block is TitleLayout) != blocks.Any(b => b is TitleLayout))
            return false;
        // Front matter sits above the title line: added, changed or removed, the page is built again.
        var onTop = old[0].Block is FrontMatterLayout;
        if (onTop ? blocks.Count == 0 || !LayoutEquality.Same(old[0].Block, blocks[0]) : blocks is [FrontMatterLayout, ..])
            return false;
        // The block of the open text, or of one closed since: it is never taken for unchanged.
        var slot = _activeEdit is { } open ? SlotOf(open) : _frozenEditSlot;
        var held = slot is null ? -1 : panel.Children.IndexOf(slot) - lead;
        for (var i = 0; i < old.Count; i++)
            if (i != held && panel.Children[onTop && i == 0 ? 0 : lead + i] != old[i].Vis)
                return false;

        var same = 0;
        while (same < old.Count && same < blocks.Count && same != held
               && LayoutEquality.Same(old[same].Block, blocks[same]))
            same++;
        var sameAfter = 0;
        while (sameAfter < old.Count - same && sameAfter < blocks.Count - same && old.Count - 1 - sameAfter != held
               && LayoutEquality.Same(old[^(sameAfter + 1)].Block, blocks[blocks.Count - 1 - sameAfter]))
            sameAfter++;

        var goesOn = -1; // the open text's block on the new page
        if (_activeEdit is { } text)
        {
            var lines = IncludeExpansionMap.FromLineOrigins(_doc?.LineOrigins);
            for (var i = same; held >= 0 && goesOn < 0 && i < blocks.Count - sameAfter; i++)
                if (GoesOnIn(text, old[held].Block, blocks[i], i + 1 < blocks.Count ? blocks[i + 1] : null, lines)) goesOn = i;
            if (goesOn < 0) return false;
            // The texts around the open one take the new render's: their place in the source moved with what was typed.
            if (slot != text.Host && (RenderBlock(blocks[goesOn], style) is not { } drawn || !SwapAround(slot!, drawn, text.Host))) return false;
        }

        var map = new List<(Control Vis, BlockLayout Block)>(blocks.Count);
        var shifts = new Dictionary<Control, int>();
        for (var i = 0; i < same; i++)
            map.Add(Kept(old[i], blocks[i], shifts));
        var fresh = new List<Control>();
        var above = 0; // how many of them are above the open text
        for (var i = same; i < blocks.Count - sameAfter; i++)
        {
            if (i == goesOn)
            {
                above = fresh.Count;
                map.Add((slot!, blocks[i]));
                continue;
            }
            if (RenderBlock(blocks[i], style) is not { } vis) continue;
            fresh.Add(vis);
            map.Add((vis, blocks[i]));
        }
        for (var i = sameAfter; i > 0; i--)
            map.Add(Kept(old[^i], blocks[blocks.Count - i], shifts));

        if (goesOn < 0)
        {
            panel.Children.RemoveRange(lead + same, old.Count - same - sameAfter);
            panel.Children.InsertRange(lead + same, fresh);
        }
        else
        {
            // Around the open text: taken out, even to go right back in, it would lose the keyboard.
            panel.Children.RemoveRange(lead + held + 1, old.Count - sameAfter - held - 1);
            panel.Children.InsertRange(lead + held + 1, fresh.Skip(above).ToList());
            panel.Children.RemoveRange(lead + same, held - same);
            panel.Children.InsertRange(lead + same, fresh.Take(above).ToList());
        }
        _blockMap = map;
        _lineShift = shifts;
        _frozenEditSlot = null;
        if (_activeEdit is { } edit)
        {
            _current = map.FindIndex(b => b.Vis == slot);
            edit.Restore = () => Redraw(slot!);
            if (edit.Cell is var (row, cell)) _lastCell = (_current, row, cell);
            edit.Text?.Know(InlinesOf(edit, blocks[goesOn]));
        }
        if (fresh.Count > 0 || goesOn >= 0 || old.Count != blocks.Count || map.Count != old.Count)
        {
            _spelling.InvalidateTextCache();
            _textSelection.InvalidateTextCache();
        }
        // Re-measured from scratch on the next layout pass (MapAfterNextLayout).
        panel.MinHeight = 0;
        panel.InvalidateMeasure();
        return true;
    }

    /// <summary>Whether a new render of the page can be shown with <paramref name="edit"/> still open in it: live text,
    /// all of it in that render, with nothing half done that the next key completes.</summary>
    private bool CanGoOn(BlockEditState edit, DocumentViewModel doc) =>
        edit.Live && doc.LastRenderSucceeded && doc.RenderedDocument is not null && doc.RenderedSource == doc.SourceText
        && Typed(edit) == edit.Slice && edit.Assist is not { IsActive: true } && !HasOpenFence(edit.Slice, doc.IsMarkdown)
        && !(edit.Page is { In.Count: > 0 } && string.IsNullOrWhiteSpace(edit.Slice)); // an item or a quote with no words is none

    /// <summary>A code block or the like begun in <paramref name="text"/> and not closed: to the parser, it takes the rest of the document.</summary>
    private static bool HasOpenFence(string text, bool markdown)
    {
        string? open = null;
        foreach (var each in text.Split('\n'))
        {
            var line = each.Trim();
            if (markdown ? !line.StartsWith("```") && !line.StartsWith("~~~") : AsciiDocSyntax.Classify(line) is not [{ Kind: SyntaxKind.Delimiter }]) continue;
            if (open is null) open = line;
            else if (markdown ? line.AsSpan().Trim(line[0]).IsEmpty : line == open) open = null;
        }
        return open is not null;
    }

    private static bool Holds((int Start, int Length)? slice, int offset) => slice is var (start, length) && offset >= start && offset <= start + length;

    /// <summary>Whether <paramref name="offset"/> is in <paramref name="block"/>, or in a text of it past the end of its range.</summary>
    private bool Holds(BlockLayout block, int offset, string source, int[] lines) =>
        BlockSourceEditing.ResolveEditorSlice(source, block.Source, lines) is var (start, length) && offset >= start
        && (offset <= start + length || PageText.Of(block, null, source, _doc?.IsMarkdown == true, lines).Any(t => offset >= t.Start && offset <= t.End));

    /// <summary>The child of the page that is, or holds, the open text.</summary>
    private Control? SlotOf(BlockEditState edit) =>
        edit.Host.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.GetVisualParent() == _renderedRoot);

    /// <summary>Whether <paramref name="now"/>, followed by <paramref name="next"/> on a page just rendered, is still the block
    /// <paramref name="was"/> that <paramref name="edit"/> is open in: of the same kind, with the same text and no other.</summary>
    private bool GoesOnIn(BlockEditState edit, BlockLayout was, BlockLayout now, BlockLayout? next, int[] lines)
    {
        if (_doc is null || was.GetType() != now.GetType() || (was as HeadingLayout)?.Level != (now as HeadingLayout)?.Level) return false;
        var end = edit.Start + edit.Length;
        var words = edit.Start + edit.Length - edit.Slice.AsSpan().TrimStart().Length;
        if (edit.Cell is var (row, cell))
            return was is TableLayout before && now is TableLayout table
                && before.Rows.Select(r => r.Cells.Count).SequenceEqual(table.Rows.Select(r => r.Cells.Count))
                && (words == end || CellSlice(table, row, cell, _doc.SourceText, lines) is var (at, length) && at == words && at + length <= end);
        if (edit.Page is not { } page) return false; // a description list: its range says all
        if (page.Prefix.EndsWith('>') && words > edit.Start) return false; // the space typed after a > is the quote's mark
        var texts = PageText.Of(now, null, _doc.SourceText, _doc.IsMarkdown, lines);
        return texts.Count == edit.Count && texts[edit.Number] is var text && text.Start == words && text.End <= end
            && text.Layout.GetType() == page.Layout.GetType() && text.In.Count == page.In.Count
            && (text.Layout as HeadingLayout)?.Level == (page.Layout as HeadingLayout)?.Level
            && (text.Layout as ListItemLayout)?.Checked is null == (page.Layout as ListItemLayout)?.Checked is null
            && (next is null || BlockSourceEditing.ResolveEditorSlice(_doc.SourceText, next.Source, lines) is not var (after, _) || after >= end);
    }

    /// <summary>What the page has for the open text, in its block as just rendered.</summary>
    private IReadOnlyList<InlineLayout> InlinesOf(BlockEditState edit, BlockLayout block) =>
        edit.Cell is var (row, cell) ? ((TableLayout)block).Rows[row].Cells[cell].Inlines
        : PageText.Of(block, null, _doc!.SourceText, _doc.IsMarkdown, IncludeExpansionMap.FromLineOrigins(_doc.LineOrigins))[edit.Number].Inlines;

    /// <summary>The block whose text was open in <paramref name="slot"/>, as the page now draws it.</summary>
    private void Redraw(Control slot)
    {
        if (_renderedRoot is not Panel panel || _blockMap.FindIndex(b => b.Vis == slot) is not (>= 0 and var i)
            || RenderBlock(_blockMap[i].Block, _frame?.Style) is not { } drawn)
            return;
        (Control, double)? keep = TopInView(slot) is { } at ? (drawn, at) : null;
        panel.Children[panel.Children.IndexOf(slot)] = drawn;
        _blockMap[i] = (drawn, _blockMap[i].Block);
        _spelling.InvalidateTextCache();
        _textSelection.InvalidateTextCache();
        MapAfterNextLayout(keep);
    }

    /// <summary>What is around <paramref name="open"/> in <paramref name="shown"/> gives way to its like in <paramref name="drawn"/>,
    /// the same block drawn again. False, and nothing done, when the two aren't built alike.</summary>
    private static bool SwapAround(Control shown, Control drawn, Control open)
    {
        var swaps = new List<Action>();
        if (!Find(shown, drawn)) return false;
        foreach (var swap in swaps) swap();
        return true;

        bool Find(Control was, Control now)
        {
            if (was == open) return true;
            if (was is Decorator { Child: { } wasIn } && now is Decorator { Child: { } nowIn }) return Find(wasIn, nowIn);
            if (was is not Panel old || now is not Panel fresh || old.Children.Count != fresh.Children.Count) return false;
            var found = false;
            for (var i = 0; i < old.Children.Count; i++)
            {
                var (at, child) = (i, fresh.Children[i]);
                if (!found && IsAncestorOrSelf(old.Children[i], open))
                {
                    if (!Find(old.Children[i], child)) return false;
                    found = true;
                }
                else
                    swaps.Add(() =>
                    {
                        fresh.Children.Remove(child);
                        old.Children[at] = child;
                    });
            }
            return found;
        }
    }

    private static Control? RenderBlock(BlockLayout block, PdfRenderOptions? style) => block switch
    {
        FrontMatterLayout frontMatter => frontMatter.Render(_avaloniaRenderer.Theme, IsDarkTheme),
        TitleLayout title => title.Render(_avaloniaRenderer.Theme, TitleGap(style)),
        _ => _avaloniaRenderer.Render(block),
    };

    private static double? TitleGap(PdfRenderOptions? style) => style?.TitleMarginBottom * PreviewStyle.DipPerPoint;

    /// <summary>True for a block that stays where it is, at the top: the front matter only works as the file's first lines,
    /// and the title only with no text above it.</summary>
    private bool StaysOnTop(int i) => i >= 0 && i < _blockMap.Count && _blockMap[i].Block is FrontMatterLayout or TitleLayout;

    /// <summary>Where a block put after <paramref name="block"/>, whose source ends at <paramref name="end"/>, goes. After the
    /// title that is below the lines that belong to it (author, attributes). After front matter, below the title line
    /// too, shown or not: with anything above it, it is no longer the title.</summary>
    private int InsertionPoint(BlockLayout block, int end)
    {
        if (_doc is null || block is not (FrontMatterLayout or TitleLayout) || (block is TitleLayout && _doc.IsMarkdown)) return end;
        var text = _doc.SourceText;
        var body = _blockMap.Where(b => b.Block is not (FrontMatterLayout or TitleLayout))
            .Select(b => SliceOf(b.Block)).FirstOrDefault(s => s is not null); // a table of contents has none
        var next = body is (int start, _) ? Math.Max(start, end) : text.Length;
        if (block is TitleLayout && HeaderEnd().Match(text, end, next - end) is { Success: true } blank) return blank.Index;
        return text.AsSpan(0, next).TrimEnd().Length;
    }

    /// <summary>The blank line that ends an AsciiDoc header.</summary>
    // ponytail: a //// comment in the header with a blank line of its own ends it here too soon.
    [GeneratedRegex(@"\r?\n[ \t]*\r?\n")]
    private static partial Regex HeaderEnd();

    /// <summary>A kept visual now standing for <paramref name="block"/>, which
    /// may sit lower or higher in the source than when the visual was rendered.</summary>
    private (Control Vis, BlockLayout Block) Kept(
        (Control Vis, BlockLayout Block) old, BlockLayout block, Dictionary<Control, int> shifts)
    {
        var shift = _lineShift.GetValueOrDefault(old.Vis);
        if (!block.Source.IsNone && !old.Block.Source.IsNone)
            shift += block.Source.Start.Line - old.Block.Source.Start.Line;
        if (shift != 0)
            shifts[old.Vis] = shift;
        return (old.Vis, block);
    }

    /// <summary>An inline's stamped source range, moved to where its block sits now.</summary>
    internal SourceRange CurrentRange(Visual from, SourceRange range)
    {
        if (range.IsNone || _lineShift.Count == 0) return range;
        for (var v = from; v is not null; v = v.GetVisualParent())
        {
            if (v is Control c && _lineShift.TryGetValue(c, out var shift))
                return new SourceRange(Shift(range.Start), Shift(range.End));

            SourcePosition Shift(SourcePosition p) => p.IsNone ? p : p with { Line = p.Line + shift };
        }
        return range;
    }

    /// <summary>
    /// Build the (sourceLine → Y) map once the visual tree has been laid
    /// out. LayoutUpdated fires whenever any descendant is measured/arranged
    /// — we attach once and detach inside the handler so it only fires for
    /// the next layout pass.
    /// </summary>
    /// <param name="keep">What the reader looks at, and how far down the view it was (<see cref="TopInView"/>): the page scrolls to leave it there.</param>
    private void MapAfterNextLayout((Control Text, double Y)? keep = null)
    {
        _lineMap = null;
        ApplyFolds();
        var inText = keep is not null || _pendingReentry is { Around: true }; // one types in it, or did a moment ago
        EventHandler? handler = null;
        handler = (s, e) =>
        {
            PreviewScroll.LayoutUpdated -= handler!;

            // Walk the ENTIRE visual subtree (not just direct children)
            // looking for the deepest-paint Y. If anything paints past
            // the root panel's reported height, force MinHeight to
            // accommodate it.
            if (_renderedRoot is Panel panel)
            {
                var deepBottom = FindDeepestBottom(panel);
                if (deepBottom > panel.Bounds.Height + 0.5)
                    panel.MinHeight = deepBottom;
            }

            _lineMap = BuildLineMap();
            if (keep is var (text, was) && TopInView(text) is { } y && Math.Abs(y - was) > 0.5)
            {
                SuppressReverseSync = true;
                PreviewScroll.Offset += new Vector(0, y - was);
                Dispatcher.UIThread.Post(() => SuppressReverseSync = false, DispatcherPriority.Background);
            }
            if (_doc is not null && _frame is not null) // the page's own theme: the renderer is shared
            {
                _spelling.Check(Reading ? null : _renderedRoot, // nothing to correct while reading
                    _frame.Theme.MonospaceFont, SpellingController.Language(_doc.SourceText, _doc.IsMarkdown), WrittenHere);
                _textSelection.Reset(Reading ? _renderedRoot : null, TableGrids(), _frame.Theme.MonospaceFont);
            }

            // A click that committed an edit and landed on another block (or
            // table cell) queued it; now that the map + _astToEditor are
            // rebuilt, open it. Posted so it runs after this layout settles.
            // Not on a page of older text: a later change (a new row) is still to render.
            if (_pendingReentry is { } reentry && _doc?.SourceText == _panelSource)
            {
                _pendingReentry = null;
                Dispatcher.UIThread.Post(() => ConsumeReentry(reentry));
            }
            // A block moved or deleted from the keyboard: the keyboard goes on with it,
            // unless it went elsewhere meanwhile.
            if (_refocusCurrent && _doc?.SourceText == _panelSource)
            {
                _refocusCurrent = false;
                var turnInto = _turnIntoAfterRender;
                _turnIntoAfterRender = false;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_activeEdit is null && (FocusedElement is null || PreviewScroll.IsKeyboardFocusWithin))
                    {
                        FocusBlock(Math.Min(_current, _blockMap.Count - 1));
                        if (turnInto) ShowTurnIntoMenu(_current);
                    }
                });
            }
            if (FocusedElement == PreviewScroll) RefocusSoon(); // given the keyboard while it had no blocks yet
            if (FindBar.IsVisible) FindMatches(keepPlace: true); // the new text's matches, at the same one

            // Re-apply the last sync position so the preview doesn't jump
            // to the top after each re-render. This is the app driving the
            // preview, NOT a user scroll — suppress reverse-sync so the
            // resulting offset change doesn't bounce back and yank the
            // editor (toward the error line, where a parse error truncates
            // the line-map and any stray sync resolves). Split only: elsewhere
            // the source doesn't drive the page, and its last position is old.
            // Nor does it drive the page one types in.
            if (_lastSyncTotal > 0 && _mainVm?.EditorMode == EditorMode.Split && !inText)
            {
                SuppressReverseSync = true;
                SyncToSourceLine(_lastSyncLine, _lastSyncFrac, _lastSyncTotal, _lastSyncToEnd);
                Dispatcher.UIThread.Post(
                    () => SuppressReverseSync = false, DispatcherPriority.Background);
            }

            // In WYSIWYG a tab just shown goes back to where it was; in the
            // other modes the source does it and the preview follows.
            if (_restoreTopLine)
            {
                _restoreTopLine = false;
                if (_mainVm?.EditorMode is EditorMode.Wysiwyg or EditorMode.Read && _doc is not null)
                {
                    SuppressReverseSync = true;
                    if (_doc.TopLine > 0)
                        ScrollToLine(_doc.TopLine, SourceLineCount(_doc));
                    else
                        PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, 0);
                    Dispatcher.UIThread.Post(
                        () => SuppressReverseSync = false, DispatcherPriority.Background);
                }
            }
        };
        PreviewScroll.LayoutUpdated += handler;
        if (_pendingReentry is not null) UpdateLayout(); // a text opens there: before the next key
    }

    /// <summary>How far down the view <paramref name="shown"/> is, a scroll not laid out yet counted in.</summary>
    private double? TopInView(Control shown) => shown.TranslatePoint(default, PreviewHost)?.Y - PreviewScroll.Offset.Y;

    private static int SourceLineCount(DocumentViewModel doc) => doc.SourceText.AsSpan().Count('\n') + 1;

    /// <summary>In WYSIWYG the page is the view: its top line is the tab's position.</summary>
    private void RememberTopLine()
    {
        if (_restoreTopLine || _doc is null || _lineMap is null || _mainVm?.EditorMode is not (EditorMode.Wysiwyg or EditorMode.Read)) return;
        _doc.TopLine = ScrollSyncCalculator.ComputeSourceLineFromPreviewY(
            PreviewScroll.Offset.Y, _lineMap, SourceLineCount(_doc), PreviewScroll.Extent.Height).Line;
    }

    /// <summary>
    /// A hairline in the theme's border colour around a page: the preview
    /// shares the editor's surface, and in either theme that surface is close
    /// to the page's colour, so the edge is what reads as "a sheet of paper".
    /// </summary>
    private Border PageEdge(Border page)
    {
        page.BorderThickness = new Thickness(1);
        page.CornerRadius = new CornerRadius(3);
        page.ClipToBounds = true;
        page.Bind(Border.BorderBrushProperty, this.GetResourceObservable("ForgeBorderBrush"));
        return page;
    }

    /// <summary>
    /// Zoom scales the whole preview (page width included), so a larger zoom
    /// also uses more of the window's width. Fit Width scales the page to the
    /// pane instead, keeping its line breaks.
    /// </summary>
    private LayoutTransformControl Zoomed(Control child, double pageWidth, DocumentViewModel doc)
    {
        var zoom = doc.ZoomLevel / 100.0;
        if (_mainVm?.PreviewFitWidth == true && PreviewScroll.Viewport.Width > 0)
            zoom = Math.Clamp((PreviewScroll.Viewport.Width - PreviewHost.Margin.Left - PreviewHost.Margin.Right
                - 2 * FitWidthGap) / pageWidth, 0.25, 4);
        _renderedViewportWidth = PreviewScroll.Viewport.Width;
        return new LayoutTransformControl
        {
            LayoutTransform = new ScaleTransform(zoom, zoom),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ClipToBounds = false, // the frame of an open block reaches past the page's text
            Child = new Decorator { Child = child }, // the zoom leaves its child's own offset unscaled: the page is centred in here
        };
    }

    /// <summary>
    /// Render the document as the PDF export's pages (print-like preview):
    /// AdocNet lays the pages out with the active style (title page, running
    /// content, TOC page numbers), off the UI thread, then draws them. The
    /// interactive state (block map, line map) is cleared — this is a reading
    /// mode — and the scroll offset is preserved across re-renders so typing
    /// in Split mode doesn't snap the pages back to the top.
    /// </summary>
    private async void RenderPagePreview(DocumentViewModel doc, DocumentLayout layout, PdfRenderOptions pdf, int generation)
    {
        if (_pageLayoutRunning)
        {
            _pageLayoutQueued = true;
            return;
        }
        _pageLayoutRunning = true;
        try
        {
            await LayOutPagesAsync(doc, layout, pdf, generation);
        }
        finally
        {
            _pageLayoutRunning = false;
            if (_pageLayoutQueued)
            {
                _pageLayoutQueued = false;
                if (_doc is not null) UpdatePreview(_doc);
            }
        }
    }

    private async Task LayOutPagesAsync(DocumentViewModel doc, DocumentLayout layout, PdfRenderOptions pdf, int generation)
    {
        var savedOffset = PreviewScroll.Offset.Y;
        var document = doc.RenderedDocument!;
        try
        {
            // Formulas take their typeset height, as in the exported PDF.
            var pdfWithFormulas = new PdfRenderOptions(pdf) { StemRenderer = Ascolotl.Export.Formulas.Renderer };
            var pages = await Task.Run(() => new PdfRenderer().LayoutPages(document, pdfWithFormulas));
            if (generation != _renderGeneration)
                return;
            var paper = _pagedRenderer.Render(layout, pages, PageLayoutOptions.FromPdf(pdf));
            paper.SetValue(TextElement.ForegroundProperty, Brushes.Black); // printed text, not the dark theme's light one
            // A page keeps its width, wider than the pane or not; fitted, only the space around it would scroll.
            PreviewScroll.HorizontalScrollBarVisibility = _mainVm?.PreviewFitWidth == true ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            Shown = Zoomed(paper, pdf.PageWidth * PreviewStyle.DipPerPoint, doc);
        }
        catch (Exception ex)
        {
            // async void: an escaping exception would end the app.
            if (generation != _renderGeneration) return;
            Shown = null;
            StatusOverlay.IsVisible = true;
            StatusText.Text = string.Format(Strings.StatusPagePreviewFailed, ex.Message);
            return;
        }
        _renderedRoot = null;
        _blockMap = [];
        _lineShift = new();
        _lineMap = null;
        _spelling.InvalidateTextCache();
        _textSelection.InvalidateTextCache();

        EventHandler? handler = null;
        handler = (_, _) =>
        {
            PreviewScroll.LayoutUpdated -= handler!;
            var max = Math.Max(0, PreviewScroll.Extent.Height - PreviewScroll.Viewport.Height);
            // A tab just shown goes back to its own place in the pages; a re-render keeps the view's.
            var y = _restoreTopLine ? doc.PageScroll * PreviewScroll.Extent.Height : savedOffset;
            _restoreTopLine = false;
            SuppressReverseSync = true;
            PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, Math.Min(y, max));
            Dispatcher.UIThread.Post(() => SuppressReverseSync = false, DispatcherPriority.Background);
        };
        PreviewScroll.LayoutUpdated += handler;
    }

    /// <summary>
    /// Fires when the user scrolls the preview manually: maps the current
    /// scroll offset back to a source line via the inverse of the line map
    /// and raises <see cref="SourceLineRequested"/>. Suppressed while the
    /// host is driving the preview from the editor.
    /// </summary>
    private void OnPreviewScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (SuppressReverseSync) return;
        // Only respond to a genuine user scroll, i.e. an actual change in the
        // vertical OFFSET. A re-render that grows or shrinks the preview reports
        // an ExtentDelta with no OffsetDelta — reacting to that would reverse-
        // sync the editor on every multi-line insertion/auto-complete, yanking
        // the caret to whatever line the new offset/extent ratio maps to (near a
        // parse error, the truncated line-map resolves that to the error line).
        if (Math.Abs(e.OffsetDelta.Y) < 0.5)
            return;
        if (_mainVm?.PagePreview == true && _doc is not null && PreviewScroll.Extent.Height > 0)
            _doc.PageScroll = Math.Clamp(PreviewScroll.Offset.Y / PreviewScroll.Extent.Height, 0, 1);
        RememberTopLine();
        if (_lastSyncTotal <= 1) return;

        var (line, frac) = ScrollSyncCalculator.ComputeSourceLineFromPreviewY(
            PreviewScroll.Offset.Y, _lineMap, _lastSyncTotal, PreviewScroll.Extent.Height);
        SourceLineRequested?.Invoke(line, frac);
    }

    /// <summary>
    /// A press in the preview: commits an open in-place edit, opens the block
    /// menus on a right-click, and otherwise opens the clicked block (or table
    /// cell) in place. In Split the source pane jumps to the click too.
    /// </summary>
    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var src = e.Source as Visual;
        if (PressProblemMark(src, e) || PressPicture(src, e) || PressHandle(src, e) || PressFold(src, e)) return;
        var clickPoint = e.GetPosition(PreviewScroll);
        var right = e.GetCurrentPoint(this).Properties.IsRightButtonPressed;
        var hit = _activeEdit is null && TryHitBlock(src, clickPoint, out var hitVis, out _) ? _blockMap.FindIndex(b => b.Vis == hitVis) : -1;
        // Shift+click selects whole blocks, from the first one so clicked to this one, to copy or move them.
        if (hit >= 0 && !right && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !Reading) // reading selects text instead
        {
            var anchor = _selectAnchor >= 0 ? _selectAnchor : hit;
            FocusBlock(hit, bringIntoView: false);
            Select(anchor);
            e.Handled = true;
            return;
        }
        // A right-click in the selection keeps it: its menu acts on all of it.
        if (!(right && Selection is var (first, last) && hit >= first && hit <= last)) ClearSelection();
        var inScrollBar = IsInScrollBar(src);
        if (!right && !Reading && CheckboxAt(src, e) is { } ticked && Tick(ticked))
        {
            e.Handled = true;
            return;
        }
        if (HandlePressDuringEdit(src, inScrollBar, e) || inScrollBar) return;

        // Page preview is a reading mode: no block editing, no insert menus —
        // the block map isn't built there, so the gestures would misfire.
        // A double-click leaves it, to the view that edits, and opens the block it was on.
        if (_mainVm?.PagePreview == true)
        {
            if (right) return;
            if (e.ClickCount == 2)
            {
                _openOffsetOnLeaving = SourceOffsetOfClickedText(clickPoint, e);
                _mainVm.PagePreview = false;
                e.Handled = true;
            }
            else if (!Reading)
                _mainVm.StatusText = Strings.StatusPagePreviewReadOnly;
            return;
        }

        // Read view, as in a word processor: a press starts selecting text, Shift extends it, a double-click
        // takes the word; a right-click offers copy and edit.
        if (Reading)
        {
            if (right)
            {
                if (TryHitBlock(src, clickPoint, out var readVis, out _)) ShowReadingMenu(readVis);
            }
            else if (e.ClickCount == 2)
                _textSelection.SelectWord(e.GetPosition(_textSelection));
            else
            {
                _textSelection.Begin(e.GetPosition(_textSelection), extend: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                _selectingText = true;
                e.Pointer.Capture(PreviewScroll); // the drag goes on past the page's edge
            }
            PreviewScroll.Focus();
            e.Handled = true;
            return;
        }

        // Block gestures, resolved with the same _blockMap hit-test as
        // click-to-source tier 2: right-click opens the block context menu.
        if (right)
        {
            if (TryHitBlock(src, clickPoint, out var menuVis, out var menuBlock))
                ShowBlockContextMenu(menuVis, menuBlock, src, clickPoint);
            else
                ShowInsertMenuAt(clickPoint);  // empty area / gap / empty doc
            e.Handled = true;
            return;
        }

        // A click opens the clicked block (or, in a table, the clicked cell's
        // content) in place, with the caret at the clicked character. In Split
        // the source pane jumps there first; the jump leaves the keyboard alone,
        // so the in-place editor takes it.
        if (_mainVm?.EditorMode == EditorMode.Split)
            JumpToSource(src, e);
        if (TryHitBlock(src, clickPoint, out var vis, out var block))
        {
            // A picture has no text to put the caret in: a click takes it, for its tools, and a second one opens its source.
            if (src is Image && block is ImageLayout && e.ClickCount == 1)
            {
                e.Handled = FocusBlock(_blockMap.FindIndex(b => b.Vis == vis), bringIntoView: false);
                return;
            }
            var entered = block is TableLayout table
                ? EnterCellEdit(vis, table, src, clickPoint, ClickedText(vis, e))
                : ClickedText(vis, e) is { } at ? EnterBlockEdit(vis, block, at) : EnterBlockEdit(vis, block, NearestText(vis, block, clickPoint));
            if (entered)
                e.Handled = true;
        }
        // A title set in the front matter is written there.
        else if (_blockMap is [(var top, FrontMatterLayout frontMatter), ..] && _renderedRoot is Panel panel
            && panel.Children.Count > _blockMap.Count + 1 && IsAncestorOrSelf(panel.Children[1], src))
            e.Handled = EnterBlockEdit(top, frontMatter, TitleKey().Match(_doc!.SourceText) is { Success: true } key ? new Place(key.Index + key.Length) : null);
        else if (_mainVm?.EditorMode == EditorMode.Wysiwyg)
            StartFreshParagraphEdit();
    }

    [GeneratedRegex(@"^title[ \t]*:[ \t]*", RegexOptions.Multiline)]
    private static partial Regex TitleKey();

    /// <summary>The checklist item whose box is under the pointer: the text the box is in, its own or its marker's. Found by its place:
    /// the box is an outline, and a press inside it goes through to the page.</summary>
    private TextBlock? CheckboxAt(Visual? src, PointerEventArgs e) =>
        TryHitBlock(src, e.GetPosition(PreviewScroll), out var vis, out _)
        && vis.GetVisualDescendants().OfType<Viewbox>().FirstOrDefault(box => new Rect(box.Bounds.Size).Inflate(3).Contains(e.GetPosition(box))) is { } hit
            ? FindAncestorTextBlock(hit) : null;

    /// <summary>Ticks the box of a checklist item, or clears it, in the source; an open block is applied first.
    /// False when the item's line can't be told.</summary>
    private bool Tick(TextBlock item)
    {
        if (_activeEdit is { Page.Layout: ListItemLayout } open && open.Host.GetVisualParent() == item.GetVisualParent())
            return FormatOnPage(open, FormatCommand.Tick, 0); // the open item's own: it stays open
        // The marker is in a column of its own, the text beside it.
        var shown = item.Inlines!.Any(i => !AvaloniaRenderer.GetSourceRange(i).IsNone) || item.GetVisualParent() is not Panel { Children: [_, TextBlock beside, ..] } ? item : beside;
        var words = shown.Inlines!.Select(AvaloniaRenderer.GetSourceRange).FirstOrDefault(r => !r.IsNone);
        if (_doc is null || words.IsNone) return false;
        var line = IncludeExpansionMap.AstLineToEditor(_astToEditor, CurrentRange(item, words).Start.Line - 1, fallback: -1);
        if (line < 0)
        {
            if (_mainVm is not null) _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
            return true;
        }
        var text = _doc.SourceText;
        // The page may be behind what was just typed, or the last box ticked: not a reason to lose a click on another line.
        if (_panelSource is null || BlockSourceEditing.LineNow(_panelSource, text, line) is not int start)
        {
            PanelIsCurrent(); // says why nothing happens
            return true;
        }
        var end = text.IndexOf('\n', start) is var nl and >= 0 ? nl : text.Length;
        if (Checkbox.Toggled(text[start..end]) is not var (at, mark)) return false;
        at += start;
        if (_activeEdit is { } edit)
        {
            CommitBlockEdit();
            if (at >= edit.Start + edit.Length) at += _doc.SourceText.Length - text.Length; // the applied text moved it
        }
        if (_blockMap.FindIndex(b => IsAncestorOrSelf(b.Vis, item)) is var block and >= 0) _current = block;
        _doc.SourceText = _doc.SourceText.Remove(at, 1).Insert(at, mark.ToString());
        _mainVm?.RequestRender(immediate: true); // the box turns at once, ready for the next one
        return true;
    }

    /// <summary>
    /// Where the text under the pointer is in the source: Page Preview keeps no source positions, so the words
    /// around the click are looked for in the text. The first match wins; null when there is none.
    /// </summary>
    private int? SourceOffsetOfClickedText(Point pointInScroll, PointerPressedEventArgs e)
    {
        var tb = PreviewScroll.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.IsEffectivelyVisible && t.Inlines is { Count: > 0 }
            && PreviewScroll.TranslatePoint(pointInScroll, t) is { } at && new Rect(t.Bounds.Size).Contains(at));
        if (_doc is null || tb?.Inlines is not { } inlines) return null;
        var shown = new System.Text.StringBuilder();
        foreach (var run in inlines.OfType<Run>()) shown.Append(run.Text);
        var text = shown.ToString();
        if (text.Length == 0) return null;
        int at;
        try { at = Math.Clamp(tb.TextLayout.HitTestPoint(e.GetPosition(tb)).TextPosition, 0, text.Length - 1); }
        catch { return null; }
        var from = Math.Max(0, at - 12);
        var snippet = text.Substring(from, Math.Min(text.Length - from, 28));
        var found = snippet.Trim().Length < 3 ? -1 : _doc.SourceText.IndexOf(snippet, StringComparison.Ordinal);
        return found < 0 ? null : found + (at - from);
    }

    /// <summary>The editor line and column of the text under the pointer, from the rendered inline's source range.</summary>
    private bool TryEditorPositionAt(Visual? src, PointerPressedEventArgs e, out int line, out int column)
    {
        line = column = 0;
        var tb = FindAncestorTextBlock(src);
        if (tb is null || tb.Inlines is not { Count: > 0 }) return false;
        var sr = SourceRange.None;
        try
        {
            var hit = tb.TextLayout.HitTestPoint(e.GetPosition(tb));
            int pos = 0;
            if (!TryFindInlineRange(tb.Inlines, ref pos, hit.TextPosition, SourceRange.None, out sr))
                sr = SourceRange.None;
            sr = CurrentRange(tb, sr);
        }
        catch { sr = SourceRange.None; }
        if (sr.IsNone) return false;
        line = IncludeExpansionMap.AstLineToEditor(_astToEditor, sr.Start.Line - 1, fallback: -1);
        column = Math.Max(0, sr.Start.Column - 1);
        return line >= 0;
    }

    /// <summary>
    /// Click-to-source, in three tiers of decreasing precision:
    /// <list type="number">
    ///   <item>Inline hit-test — the <see cref="TextBlock"/> under the pointer
    ///     is hit-tested to the exact rendered <see cref="Inline"/>, whose
    ///     stamped <see cref="AvaloniaRenderer.SourceRangeProperty"/> is now
    ///     ABSOLUTE (AdocNet 1.0.10, upstream #38) — gives line AND column, so
    ///     the caret lands on the clicked word.</item>
    ///   <item>Block hit-test — the click's top-level block (or table row) via
    ///     <see cref="_blockMap"/>, using its absolute source line (column 0).
    ///     Covers clicks on cell padding / block chrome with no inline.</item>
    ///   <item>Line-map inverse by Y — clicks in inter-block gaps.</item>
    /// </list>
    /// </summary>
    private void JumpToSource(Visual? src, PointerPressedEventArgs e)
    {
        if (_lastSyncTotal <= 1) return;

        var pPreview = e.GetPosition(PreviewScroll);

        // Tier 1: exact inline hit-test → absolute line + column.
        if (TryEditorPositionAt(src, e, out var hitLine, out var hitColumn))
        {
            SourceLineClicked?.Invoke(hitLine, hitColumn, pPreview.Y);
            return;
        }

        // Tier 2: exact block hit — find the top-level block whose visual
        // contains the click target, then resolve to its (or its table row's)
        // absolute source line.
        foreach (var (vis, block) in _blockMap)
        {
            if (!IsAncestorOrSelf(vis, src)) continue;

            var chosen = block.Source;

            if (block is TableLayout table)
            {
                var grid = vis as Grid ?? FindDescendantGrid(vis);
                var row = grid is not null ? FindGridRowOf(grid, src) : -1;
                if (row >= 0 && row < table.Rows.Count && !table.Rows[row].Source.IsNone)
                    chosen = table.Rows[row].Source;
            }

            if (!chosen.IsNone)
            {
                var editorLine = IncludeExpansionMap.AstLineToEditor(_astToEditor, chosen.Start.Line - 1, fallback: -1);
                if (editorLine >= 0)
                {
                    SourceLineClicked?.Invoke(editorLine, 0, pPreview.Y);
                    return;
                }
            }
            break; // click is inside this block but it's unmapped (e.g. from
                   // an include); fall through to the line-map inverse.
        }

        // Tier 3: line-map inverse by Y (click in inter-block gap or on a
        // block with no source range).
        if (_lineMap is null || _lineMap.Count == 0) return;
        var contentY = pPreview.Y + PreviewScroll.Offset.Y;
        var (line, _) = ScrollSyncCalculator.ComputeSourceLineFromPreviewY(
            contentY, _lineMap, _lastSyncTotal, PreviewScroll.Extent.Height);
        SourceLineClicked?.Invoke(line, 0, pPreview.Y);
    }

    /// <summary>
    /// While an in-place edit is open: presses inside the inline editor belong
    /// to it, scrollbar presses keep it alive (the user may just be scrolling to
    /// check context), and any other press commits it (the preview's content is
    /// mostly non-focusable, so LostFocus alone doesn't fire for clicks into dead
    /// space). True when the press was dealt with here.
    /// </summary>
    private bool HandlePressDuringEdit(Visual? src, bool inScrollBar, PointerPressedEventArgs e)
    {
        if (_activeEdit is null) return false;
        if (inScrollBar || IsAncestorOrSelf(_activeEdit.Host, src) || IsAncestorOrSelf(_formatBar, src) || IsAncestorOrSelf(_linkBar, src))
        {
            // A press on what takes no keyboard (the bar, Apply, Cancel, the scroll bar) gives it to the page
            // around it: back to the text, or losing it would apply the edit before the button acts.
            if (!_activeEdit.Editor.IsKeyboardFocusWithin)
            {
                var place = PreviewScroll.Offset;
                _activeEdit.Editor.TextArea.Focus();
                PreviewScroll.Offset = place; // taking the keyboard scrolls the text into view
            }
            return true;
        }

        // A left-click on ANOTHER block queues that block — or, inside a table,
        // the specific clicked cell — so the same click also opens it.
        _pendingReentry = null;
        if (_doc is not null && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            var cp = e.GetPosition(PreviewScroll);
            if (TryHitBlock(src, cp, out var nextVis, out var nextBlock) && SliceOf(nextBlock) is (int ns, _))
            {
                var caret = ClickedText(nextVis, e);
                if (nextBlock is TableLayout nextTable
                    && TryResolveCell(nextVis, nextTable, src, cp, out _, out var rr, out var ci))
                    _pendingReentry = new(ns, rr, ci, Caret: caret);
                else if (nextBlock is not TableLayout)
                    _pendingReentry = new(ns, Caret: caret ?? NearestText(nextVis, nextBlock, cp));
            }
        }

        // The press also moves the keyboard to the page, whose LostFocus may commit
        // first and open the queued block: that one stays open.
        var pressed = _activeEdit;
        Dispatcher.UIThread.Post(() => { if (_activeEdit == pressed) CommitBlockEdit(); });
        e.Handled = true;
        return true;
    }

    // ── Block-WYSIWYG: in-place editing ──────────────────────────────────
    //
    // Modeled on the upstream samples/AdocNet.Avalonia.Editor: a
    // clicked block's rendered visual is swapped in the panel for a small
    // AvaloniaEdit editor seeded with the block's source slice. In live text
    // typing is the edit: each pause writes the slice back into
    // DocumentViewModel.SourceText (single source of truth), and the page is
    // drawn again around the editor, which stays. In a box of source Ctrl+Enter
    // or clicking away writes it, once, and Escape drops it.
    // Unlike the upstream sample, slices are resolved through the include-
    // expansion map, so blocks that originate in include::d files are
    // detected and refused instead of corrupting the wrong lines.

    /// <summary>
    /// Find the top-level rendered block the click belongs to. Tries visual
    /// ancestry first (precise — the click landed on rendered content), then
    /// falls back to geometry: the block whose rendered bounds contain the
    /// click point. The geometric pass is what lets a click anywhere in a
    /// block — including the transparent gaps inside a table cell, which
    /// aren't hit-test visible — resolve to that block.
    /// </summary>
    private bool TryHitBlock(Visual? from, Point pointInScroll, out Control vis, out BlockLayout block)
    {
        foreach (var (v, b) in _blockMap)
        {
            if (IsAncestorOrSelf(v, from))
            {
                vis = v;
                block = b;
                return true;
            }
        }

        foreach (var (v, b) in _blockMap)
        {
            if (v.IsVisible && PreviewScroll.TranslatePoint(pointInScroll, v) is Point local
                && new Rect(v.Bounds.Size).Contains(local))
            {
                vis = v;
                block = b;
                return true;
            }
        }

        vis = null!;
        block = null!;
        return false;
    }

    /// <summary>Scrolls to the place a double-click in Page Preview was on and opens its block.</summary>
    private void OpenBlockLeftOn()
    {
        if (_openOffsetOnLeaving is not { } offset || _doc is null) return;
        _openOffsetOnLeaving = null;
        if (_mainVm?.PagePreview == true || Reading) return;
        var text = _doc.SourceText;
        var line = text.AsSpan(0, Math.Min(offset, text.Length)).Count('\n');
        ScrollToSourceLine(line, SourceLineCount(_doc));
        var found = BlockAtLine(line);
        if (found < 0 || _blockMap[found].Block is TableLayout) return;
        EnterBlockEdit(_blockMap[found].Vis, _blockMap[found].Block, new Place(offset));
    }

    /// <summary>The last block that starts at or above this 0-based line of the source; -1 for none.</summary>
    private int BlockAtLine(int line) =>
        _blockMap.FindLastIndex(b => IncludeExpansionMap.AstLineToEditor(_astToEditor, b.Block.Source.Start.Line - 1, fallback: -1) is >= 0 and var start && start <= line);

    /// <summary>
    /// Swap one text of a rendered block (a paragraph, a list item, a paragraph of
    /// a quote) for an in-place editor, or a block that isn't text whole.
    /// <paramref name="caretAt"/>, when given, is the clicked character, its offset
    /// that in the whole source: the text around it opens, the caret there; else
    /// the first one. Returns false when the block can't be edited (no source
    /// range, or it originates in an included file).
    /// </summary>
    /// <param name="asSource">All of the block as it is written, in a box.</param>
    private bool EnterBlockEdit(Control blockVis, BlockLayout block, Place? caretAt = null, bool asSource = false)
    {
        if (_doc is null) return false;

        // Entering an edit supersedes any queued chain-re-entry.
        _pendingReentry = null;
        if (!PanelIsCurrent()) return false;

        var text = _doc.SourceText;
        var slice = SliceOf(block);
        if (slice is null)
        {
            if (_mainVm is not null)
                _mainVm.StatusText = Strings.StatusBlockFromInclude;
            return false;
        }

        if (_renderedRoot is not Panel panel || !panel.Children.Contains(blockVis)) return false;
        MakeCurrent(blockVis);

        var texts = asSource ? [] : PageText.Of(block, blockVis, text, _doc.IsMarkdown, _astToEditor);
        var at = texts.Count == 0 ? -1 : caretAt is { Offset: var caret } ? Math.Max(0, texts.Count(t => t.Start <= caret) - 1) : 0;
        var page = at < 0 ? null : texts[at];
        var shownAs = page?.Shown ?? blockVis;
        var (start, length) = page is null ? slice.Value : (page.Start, page.Length);
        var original = text.Substring(start, length);

        // Prose looks as it does on the page; code, a table's source and the like stay source.
        var prose = page?.IsProse ?? block is DescriptionListLayout or ListLayout or QuoteLayout or AdmonitionLayout or ExampleLayout or SidebarLayout;
        // A block between two delimiter lines stays a box too: one of them half typed takes the rest of the document with it.
        var isLive = prose && !asSource && (page is not null || !HasOpenFence(original.Split('\n')[0], _doc.IsMarkdown));
        var (editor, host, live) = BuildInlineEditor(original, shownAs, isLive, prose, page, page?.Inlines);
        if (PageText.Replace(shownAs, host) is not { } restore) return false;

        BeginEdit(editor, host, live, start, length, original, restore,
            statusHint: CommandKey.Text(isLive ? Strings.StatusEditingText : Strings.StatusEditingBlock)!,
            caretInSlice: caretAt is { } place ? PlaceIn(live, place, start) : null,
            prose: prose && block is not TitleLayout, // a title is plain text, and one line: no formats or blocks in it
            page: page, number: at, count: texts.Count);
        return true;
    }

    /// <summary>
    /// Swap a single table cell's content for an in-place editor. The cell's
    /// content span is located inside the row's source slice (AdocNet only
    /// exposes row-level source ranges — see upstream issue on per-cell
    /// ranges), so only the content between the cell's delimiters is edited;
    /// specs and pipes stay untouched.
    /// </summary>
    private bool EnterCellEdit(Control tableVis, TableLayout table, Visual? clickTarget,
        Point pointInScroll, Place? caretAt = null)
    {
        if (_doc is null) return false;
        MakeCurrent(tableVis);
        if (!TryResolveCell(tableVis, table, clickTarget, pointInScroll,
                out var cellControl, out var r, out var cellIdx))
            return false;
        return EnterCellEditCore(cellControl, table, r, cellIdx, caretAt);
    }

    /// <summary>Open a cell for editing addressed by (row, column) instead of a
    /// click — re-derives the cell control from the grid by flattening the
    /// row/column into the child index (the inverse of
    /// <see cref="TryResolveCell"/>). Used to chain a commit into the
    /// just-clicked cell after the table re-renders.</summary>
    private bool EnterCellEditByIndex(Control tableVis, TableLayout table, int rowIndex, int cellIndex, Place? caretAt = null)
    {
        MakeCurrent(tableVis);
        var grid = tableVis as Grid ?? FindDescendantGrid(tableVis);
        if (grid is null) return false;

        var cellsPerRow = table.Rows.Select(r => r.Cells.Count).ToList();
        if (TableStructure.FlatCellIndex(cellsPerRow, rowIndex, cellIndex) is not int flat)
            return false;
        if (flat < 0 || flat >= grid.Children.Count) return false;
        if (grid.Children[flat] is not Control cellControl) return false;
        return EnterCellEditCore(cellControl, table, rowIndex, cellIndex, caretAt);
    }

    /// <summary>A cell's slice of the source. An empty Markdown cell has no range of its own: it is found between its pipes.</summary>
    private (int Start, int Length)? CellSlice(TableLayout table, int r, int c) =>
        _doc is null ? null : CellSlice(table, r, c, _doc.SourceText, _astToEditor);

    private (int Start, int Length)? CellSlice(TableLayout table, int r, int c, string text, int[] lines)
    {
        var cell = table.Rows[r].Cells[c];
        return BlockSourceEditing.ResolveCellSlice(text, cell.Source, lines)
            ?? (_doc is { IsMarkdown: true } && cell.Source.IsNone
                ? BlockSourceEditing.EmptyMarkdownCell(text, table.Source, r, c, lines) : null);
    }

    /// <summary>A block's slice of the source, also while what is typed in the open text has moved it on from the page shown.
    /// Null for a block from an included file.</summary>
    // ponytail: one stretch typed in, so not exact for the open block itself, nor between two changes far apart.
    private (int Start, int Length)? SliceOf(BlockLayout block) =>
        _doc is not null && BlockSourceEditing.ResolveEditorSlice(_panelSource ?? _doc.SourceText, block.Source, _astToEditor) is (int start, int length)
            ? (InSource(start), length) : null;

    /// <summary>Where a place in the text the page was drawn from is in the text of now.</summary>
    private int InSource(int offset)
    {
        if (_doc is null || _panelSource is null || _panelSource == _doc.SourceText) return offset;
        var (_, oldEnd, newEnd) = BlockSourceEditing.Difference(_panelSource, _doc.SourceText);
        return offset >= oldEnd ? offset + newEnd - oldEnd : offset;
    }

    private bool EnterCellEditCore(Control cellControl, TableLayout table, int r, int cellIdx,
        Place? caretAt)
    {
        if (_doc is null) return false;

        // Entering an edit supersedes any queued chain-re-entry.
        _pendingReentry = null;
        if (!PanelIsCurrent()) return false;

        var text = _doc.SourceText;
        // AdocNet 1.0.13 (#45) exposes a per-cell Source range covering exactly
        // the cell's content (no delimiters, no cell-spec prefix), so we splice
        // it directly — only an empty Markdown cell is looked for in its row.
        var cellSlice = CellSlice(table, r, cellIdx);
        if (cellSlice is null)
        {
            if (_mainVm is not null)
                _mainVm.StatusText = Strings.StatusCellFromInclude;
            return false;
        }

        var (start, length) = cellSlice.Value;
        var original = text.Substring(start, length);

        var (editor, host, live) = BuildInlineEditor(original,
            cellControl.GetSelfAndVisualDescendants().OfType<TextBlock>().FirstOrDefault() ?? cellControl, isLive: true, prose: true, inlines: table.Rows[r].Cells[cellIdx].Inlines);

        // The renderer wraps each cell in a Border: its child goes, so the grid placement (row/col/spans) is untouched.
        if (PageText.Replace((cellControl as Border)?.Child ?? cellControl, host) is not { } restore) return false;

        BeginEdit(editor, host, live, start, length, original, restore,
            statusHint: CommandKey.Text(Strings.StatusEditingCell)!,
            caretInSlice: caretAt is { } at ? PlaceIn(live, at, start) : null, cell: (r, cellIdx));
        if (_activeEdit?.Assist is { } assist) assist.CellTableEdit = op => TableEditAtCell(op);
        return true;
    }

    /// <summary>Common tail of both edit entry points: record state, place
    /// the caret, wire the commit/cancel handlers, focus the editor.</summary>
    private void BeginEdit(TextEditor editor, Control host, LiveText? live, int start, int length,
        string originalSlice, Action restore, string statusHint, int? caretInSlice = null, (int Row, int Cell)? cell = null, bool prose = true,
        PageText? page = null, int number = 0, int count = 0)
    {
        ClearSelection();
        if (cell is { } at && _blockMap.FindIndex(b => b.Vis == host || b.Vis.IsVisualAncestorOf(host)) is var table and >= 0)
            _lastCell = (table, at.Row, at.Cell);
        var edit = _activeEdit = new BlockEditState
        {
            Editor = editor,
            Host = host,
            Text = live,
            Restore = restore,
            Start = start,
            Slice = originalSlice,
            Source = _doc?.SourceText ?? string.Empty,
            Cell = cell,
            Page = page,
            Number = number,
            Count = count,
            Prose = prose,
            NewParagraph = _newParagraph is { } added && added.At == start && added.After == _doc?.SourceText
                ? added.Before : null,
            // The inline editor holds one block's slice, so feed the whole
            // document for anchor/attribute (document-aware) completion.
            Assist = new CompletionController(editor,
                documentSource: () => _doc?.SourceText ?? string.Empty)
            {
                Markdown = _doc?.IsMarkdown == true,
                DocumentFolder = () => _doc?.BaseDirectory,
                BlockMenu = prose && cell is null && page is { In.Count: 0 },
                InBlock = prose && page is { In.Count: > 0 } or { Layout: HeadingLayout or TitleLayout },
                LinePrefix = prose && page is not null ? page.Prefix : "",
            },
        };
        edit.Assist.LinkHere = () => LinkTools(edit);
        if (page is not null && prose) edit.Assist.OnPage = (command, level, size) => FormatOnPage(edit, command, level, size);
        _newParagraph = null;

        if (caretInSlice is int c)
            editor.CaretOffset = Math.Clamp(c, 0, length);

        // Typed-but-uncommitted text is a change: closing must prompt for it,
        // and a crash snapshot must hold it.
        var doc = _doc;
        var endsAtBar = cell is not null && doc is not null && BlockSourceEditing.EndsAtBar(doc.SourceText, start, doc.IsMarkdown);
        editor.TextChanged += (_, _) =>
        {
            if (doc is null || _activeEdit != edit) return;
            // A bar typed or pasted in a cell is a word of it. One in the slice is the table's: an undo brought two cells together.
            if (endsAtBar && !BlockSourceEditing.CellEnd().IsMatch(edit.Slice) && BlockSourceEditing.CellEnd().Matches(editor.Text) is { Count: > 0 } bars)
            {
                foreach (var bar in bars.Reverse()) editor.Document.Insert(bar.Index, "\\");
                return; // each raises this again
            }
            if (Typed(edit) == edit.Slice) doc.UnappliedEdit = null;
            else
            {
                doc.IsDirty = true;
                doc.UnappliedEdit = new(edit.Source, edit.Start, edit.Length, editor.Text);
            }
            if (live is not null) _mainVm?.RequestRender(); // after a pause, what was typed goes into the document: see WriteTyping
        };

        // KeyDown must TUNNEL: AvaloniaEdit's TextArea consumes Escape (and
        // would insert a newline for Enter variants) before a bubbling
        // handler ever sees the key. LostFocus bubbles, so the host hears it
        // from the TextArea.
        host.AddHandler(InputElement.KeyDownEvent, OnBlockEditKeyDown, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.KeyDownEvent, OnBlockEditArrow, RoutingStrategies.Bubble, handledEventsToo: true);
        host.LostFocus += OnBlockEditLostFocus;
        editor.Focus();

        // Focus the TextArea (the real input surface) once layout settles, so the
        // first keystroke lands — editor.Focus() alone leaves the programmatic
        // re-entry path (a fresh "New paragraph.") open but un-typeable. When a
        // placeholder was inserted, select its text so the first key replaces it.
        var selectAll = _selectAllOnNextEdit;
        _selectAllOnNextEdit = false;
        Dispatcher.UIThread.Post(() =>
        {
            editor.TextArea.Focus();
            if (selectAll) editor.SelectAll();
            if (_typedAhead.Length > 0 && _activeEdit == edit) editor.TextArea.PerformTextInput(_typedAhead);
            _typedAhead = "";
        }, DispatcherPriority.Input);

        if (_mainVm is not null)
            _mainVm.StatusText = edit.NewParagraph is null ? statusHint : CommandKey.Text(Strings.StatusNewParagraph)!;
        editor.TextArea.SelectionChanged += (_, _) => PlaceFormatBar();
        editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            CentreCaret();
            TakeCursor();
        };
        CentreCaret();
        TakeCursor();
    }

    /// <summary>The document's cursor is the caret of the open text: the outline and the status bar follow it.</summary>
    private void TakeCursor()
    {
        if (_activeEdit is not { Editor.TextArea.Caret: { } caret } edit || _doc is null) return;
        var before = edit.Source.AsSpan(0, edit.Start);
        _doc.PutCursorOnPage(before.Count('\n') + caret.Line,
            caret.Line == 1 ? before.Length - (before.LastIndexOf('\n') + 1) + caret.Column : caret.Column);
    }

    /// <summary>A picture or a formula as the page draws it in a line; the words it has in its place when it can't.</summary>
    private static (Control? Control, string Words) DrawInline(InlineLayout inline)
    {
        if (_avaloniaRenderer.Render(new ParagraphLayout([inline])) is not TextBlock { Inlines: { } drawn }) return (null, "");
        if (drawn is not [InlineUIContainer { Child: { } control } holder]) return (null, drawn.Text ?? "");
        holder.Child = null!; // free for the line of the editor
        return (control, "");
    }

    /// <summary>The lines of a Markdown document that say where a <c>[ref]</c> link leads, or what a <c>[^1]</c> footnote says.</summary>
    private string Definitions()
    {
        var source = _doc?.SourceText ?? "";
        if (!ReferenceEquals(source, _definitions.Source)) // asked for each text of the page, on a replacement
            _definitions = (source, string.Join('\n', Definition().Matches(source).Select(m => m.Value.TrimEnd('\r'))));
        return _definitions.Found;
    }

    private (string? Source, string Found) _definitions;

    [GeneratedRegex(@"^ {0,3}\[[^\]\r\n]+\]:.*$", RegexOptions.Multiline)]
    private static partial Regex Definition();

    /// <summary>Where <paramref name="at"/> is in the open text, which starts at <paramref name="start"/>.</summary>
    private static int PlaceIn(LiveText? live, Place at, int start) =>
        live is null ? at.Offset - start + at.Shown
        : live.OffsetOf(0, int.MaxValue).Shown == at.Length ? live.OffsetOf(0, at.InText).Offset
        : live.OffsetOf(at.Offset - start, at.Shown).Offset;

    /// <summary>
    /// The text under the click, via the inline source ranges stamped on
    /// the rendered text. Null when the click isn't over a mapped
    /// inline (e.g. block chrome, or content from an include).
    /// </summary>
    private Place? ClickedText(Control block, PointerPressedEventArgs e)
    {
        // By its place: beside the letters, as past the end of a line, the pointer is over no text.
        var tb = block.GetSelfAndVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => new Rect(t.Bounds.Size).Contains(e.GetPosition(t)));
        if (tb is null) return null;
        try
        {
            var hit = tb.TextLayout.HitTestPoint(e.GetPosition(tb));
            // Past a wrapped line: its end, not the start of the next one.
            return PlaceOf(tb, hit.TextPosition - (hit.IsTrailing && tb.TextLayout.TextLines is [.., var last] && hit.TextPosition <= last.FirstTextSourceIndex ? 1 : 0));
        }
        catch { return null; }
    }

    /// <summary>The character at <paramref name="textPos"/> in <paramref name="tb"/>, or the end of the one before it; null when its inline isn't mapped.</summary>
    private Place? PlaceOf(TextBlock tb, int textPos)
    {
        if (tb.Inlines is not { Count: > 0 }) return null;
        var pos = 0;
        if (!TryFindInlineRange(tb.Inlines, ref pos, textPos, SourceRange.None, out var sr))
        {
            pos = 0; // past the last character
            TryFindInlineRange(tb.Inlines, ref pos, textPos - 1, SourceRange.None, out sr);
        }
        if (sr.IsNone) return null;
        sr = CurrentRange(tb, sr);

        var editorLine = IncludeExpansionMap.AstLineToEditor(_astToEditor, sr.Start.Line - 1, fallback: -1);
        if (editorLine < 0) return null;

        return EditorOffsetFromLineCol(editorLine, sr.Start.Column - 1) is int start
            ? new(start, Math.Max(0, textPos - pos), Math.Max(0, textPos), PageSpelling.ShownText(tb).Length) : null;
    }

    /// <summary>The texts of a block of the page, their places those in the source of now.</summary>
    private List<PageText> TextsOf(Control vis, BlockLayout block) => _doc is null ? []
        : [.. PageText.Of(block, vis, _panelSource ?? _doc.SourceText, _doc.IsMarkdown, _astToEditor)
            .Select(t => InSource(t.Start) is var start ? t with { Start = start, Length = Math.Max(0, InSource(t.End) - start) } : t)];

    /// <summary>Where the text beside <paramref name="pointInScroll"/> starts, for a click on a bullet or a margin of a block of several; null for one text.</summary>
    private Place? NearestText(Control vis, BlockLayout block, Point pointInScroll)
    {
        if (TextsOf(vis, block) is not { Count: > 1 } texts) return null;
        return new(texts.MinBy(t => t.Shown is { } on && on.TranslatePoint(default, PreviewScroll) is { Y: var top }
            ? Math.Max(0, Math.Max(top - pointInScroll.Y, pointInScroll.Y - top - on.Bounds.Height)) : double.MaxValue)!.Start);
    }

    /// <summary>Absolute offset in the current document's source for a 0-based
    /// (line, column) of the text shown, clamping the column to the line's content.</summary>
    private int? EditorOffsetFromLineCol(int editorLine, int editorColumn)
    {
        if (_doc is null) return null;
        var text = _panelSource ?? _doc.SourceText;

        var line = 0;
        var i = 0;
        while (line < editorLine && i < text.Length)
            if (text[i++] == '\n') line++;
        if (line < editorLine) return null;

        var lineStart = i;
        var nl = text.IndexOf('\n', lineStart);
        var lineEnd = nl < 0 ? text.Length : nl;
        return InSource(lineStart + Math.Clamp(editorColumn, 0, lineEnd - lineStart));
    }

    /// <summary>
    /// Build the in-place editor: an AvaloniaEdit editor over the slice. Live text has no frame: the
    /// page with a caret in it. A box of source has a highlighted border, Apply and Cancel in its corner.
    /// The text takes the look of <paramref name="shown"/>, what it stands in for; the code font when it isn't <paramref name="prose"/>.
    /// </summary>
    /// <param name="page">The text of the page it is, for what its further lines start with.</param>
    /// <param name="inlines">What the page has for the text.</param>
    private (TextEditor Editor, Border Host, LiveText? Live) BuildInlineEditor(string slice, Control shown, bool isLive, bool prose,
        PageText? page = null, IReadOnlyList<InlineLayout>? inlines = null)
    {
        var theme = _frame?.Theme ?? _avaloniaRenderer.Theme;
        var markdown = _doc?.IsMarkdown == true;
        var editor = new AccessibleTextEditor(Strings.ModeSource)
        {
            Document = new TextDocument(slice),
            FontFamily = prose ? TextElement.GetFontFamily(shown) : theme.MonospaceFont,
            FontSize = TextElement.GetFontSize(shown),
            FontWeight = TextElement.GetFontWeight(shown),
            Foreground = TextElement.GetForeground(shown),
            ShowLineNumbers = false,
            WordWrap = true,
            Background = Brushes.Transparent,
            Padding = isLive ? default : new Thickness(8, 6),
            Options = { LineHeightFactor = 1 }, // lines as tall as the page's
        };
        var colours = new AsciiDocColorizer { Markdown = markdown, Page = isLive };
        colours.UseTheme(IsDarkTheme);
        editor.TextArea.TextView.LineTransformers.Add(colours);
        LiveText? live = null;
        if (isLive)
        {
            live = new LiveText(editor, MarksOf(slice, shown, page), DrawInline, theme, colours.MarkColour);
            live.Know(inlines ?? []);
            if (shown is TextBlock { TextAlignment: TextAlignment.Center or TextAlignment.Right } aligned)
                AlignedText.Align(editor, aligned.TextAlignment);
        }
        // As in the source editor: the system's selection colour hides the text.
        editor.TextArea.Bind(TextArea.SelectionBrushProperty, this.GetResourceObservable("ForgeAccentLightBrush"));
        editor.TextArea.SelectionForeground = null;
        editor.TextArea.Caret.CaretBrush = this.FindResource(ActualThemeVariant, "ForgeAccentBrush") as IBrush;

        if (live is not null) return (editor, new LiveHost { Child = editor, AtRight = shown is TextBlock { TextAlignment: TextAlignment.Right } }, live);
        var host = new Border
        {
            Background = new SolidColorBrush(Color.Parse(IsDarkTheme ? "#2E2A1C" : "#FFFBE6")),
            BorderBrush = new SolidColorBrush(Color.Parse(IsDarkTheme ? "#E8608A" : "#D94F7A")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
        };
        host.Child = new Grid { Children = { editor, EditChip(host) } };
        return (editor, host, null);
    }

    /// <summary>Gives the open text the width the page's text has, which is rounded up to the screen's pixels: a theme's paper
    /// leaves a fraction of one, and a word that just fits on the page would go to the next line.</summary>
    private sealed class LiveHost : Border
    {
        private double _width;

        protected override Type StyleKeyOverride => typeof(Border);

        /// <summary>The text ends at the right edge.</summary>
        public bool AtRight { get; init; }

        protected override Size MeasureOverride(Size availableSize)
        {
            var scale = LayoutHelper.GetLayoutScale(this);
            var size = LayoutHelper.RoundLayoutSizeUp(availableSize, scale, scale);
            _width = size.Width;
            return base.MeasureOverride(size);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            // A table's column can get a pixel less than it was measured with.
            if (!AtRight || _width <= finalSize.Width || double.IsInfinity(_width)) return base.ArrangeOverride(finalSize);
            Child?.Arrange(new Rect(finalSize.Width - _width, 0, _width, finalSize.Height));
            return finalSize;
        }
    }

    /// <summary>What finds the marks of a text of the page, and of what it is changed to: <paramref name="slice"/> in the source,
    /// which <paramref name="shown"/> draws.</summary>
    private Func<string, IReadOnlyDictionary<string, InlineLayout>?, LiveMarks> MarksOf(string slice, Control shown, PageText? page)
    {
        var markdown = _doc?.IsMarkdown == true;
        int? quotes = markdown && page is { In.Count: > 0 } ? page.Prefix.Count(c => c == '>') : page?.Layout is ListItemLayout ? 0 : null;
        // Every line break shows on the page (%hardbreaks).
        var keepLines = page is not null && page.Inlines.OfType<LineBreakRun>().Count() is > 0 and var breaks && breaks == slice.Count('\n');
        // A text whose marks the page shows ([subs=none]) is as written; in AsciiDoc a title too, but for its attributes.
        var title = page?.Layout is TitleLayout && !markdown;
        var asWritten = title || shown.GetSelfAndVisualDescendants().OfType<TextBlock>().FirstOrDefault() is { } text
            && PageSpelling.ShownText(text) == slice.ReplaceLineEndings(" ") && Marks(slice) is var all && (all.Swaps.Count > 0 || all.Runs.Any(r => r.TextStart > r.Start));
        // A cell's \| is a bar, but in a table of comma-separated values.
        var bars = page is null && (markdown || !shown.GetSelfAndVisualDescendants().OfType<TextBlock>().Any(t => PageSpelling.ShownText(t).Contains("\\|")));
        return (source, known) => Marks(source, known) is var found && !asWritten ? bars ? found.WithBars(source, markdown) : found
            : found with { Runs = [], Swaps = [.. found.Swaps.Where(s => title && source[s.Start] == '{')] };

        LiveMarks Marks(string source, IReadOnlyDictionary<string, InlineLayout>? known = null) =>
            LiveMarks.Find(source, markdown, _doc?.RenderedDocument?.Attributes, keepLines, quotes, markdown ? Definitions() : "", known);
    }

    /// <summary>Apply and Cancel across the open block's top edge, which leaves its text the page's width. They never take the keyboard, so pressing one does not commit first (see <see cref="OnBlockEditLostFocus"/>).</summary>
    private Border EditChip(Border frame)
    {
        // Drawn, not typed: the same weight in every font, and the colour holds under the pointer.
        Button Tool(string mark, string colour, string tip, string name, Action act)
        {
            var button = new Button
            {
                Focusable = false, Width = 24, Height = 18, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(mark),
                    Stroke = Brush.Parse(colour),
                    StrokeThickness = 2,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                },
            };
            button.Background = Brushes.Transparent;
            button.BorderThickness = new Thickness(0);
            ToolTip.SetTip(button, tip);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => act();
            return button;
        }
        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -10, 8, 0),
            Background = frame.Background,
            BorderBrush = frame.BorderBrush,
            BorderThickness = frame.BorderThickness,
            CornerRadius = frame.CornerRadius,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    Tool("M1,5.5 L4,8.5 L10,1.5", IsDarkTheme ? "#6CC070" : "#2E7D32", CommandKey.Text(Strings.InlineApplyTip)!, Strings.InlineApply, () => { CommitBlockEdit(); FocusBlock(_current); }),
                    Tool("M1,1 L9,9 M9,1 L1,9", IsDarkTheme ? "#DE6A66" : "#C0241F", Strings.InlineCancelTip, Strings.InlineCancel, () => { CancelBlockEdit(); FocusBlock(_current); }),
                },
            },
        };
    }

    private void OnBlockEditKeyDown(object? sender, KeyEventArgs e)
    {
        if (_activeEdit is not { } edit) return;

        // While a completion popup or snippet session is up, let the assist
        // controller own Esc/Tab/Enter — don't cancel the block edit out from
        // under it. (This host handler tunnels first, so it must defer.)
        var isUndo = edit.Live && e.Key is Key.Z or Key.Y
            && CommandKey.AsWritten(e.KeyModifiers) is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift);
        if (_activeEdit.Assist is { IsActive: true } assist)
        {
            if (!isUndo && (e.Key != Key.Enter || !CommandKey.AsWritten(e.KeyModifiers).HasFlag(KeyModifiers.Control))) return;
            assist.Stop(); // Ctrl+Enter applies the block, never a suggestion
        }

        if (e.Key == Key.Escape)
        {
            // A text keeps what was typed: Ctrl+Z takes it back. A new paragraph not begun goes again.
            if (edit.Live && !NotBegun(edit)) CommitBlockEdit();
            else CancelBlockEdit();
            FocusBlock(_current); // the editor is gone: the keyboard stays on its block
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && CommandKey.AsWritten(e.KeyModifiers).HasFlag(KeyModifiers.Control))
        {
            // In a table cell: applied, and a new row below to type in.
            if (_activeEdit.Cell is not { } cell || !AddRowBelow(cell.Row))
            {
                CommitBlockEdit();
                FocusBlock(_current); // an applied change: once the block is rendered again
            }
            e.Handled = true;
        }
        else if (isUndo)
        {
            // The source's history holds what was typed here, and what was before.
            (e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? _mainVm?.RedoCommand : _mainVm?.UndoCommand)?.Execute(null);
            e.Handled = true;
        }
        else if (edit.Live && e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Shift)
        {
            BreakLine(edit);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && SplitBlock())
            e.Handled = true;
        else if (_activeEdit.Cell is null && IsTurnIntoKey(e))
            e.Handled = ShowTurnIntoMenu(_current);
        else if (Hotkey(e, ApplicationCommands.SelectAll)
                 && _activeEdit.Editor.SelectionLength == _activeEdit.Editor.Text.Length)
        {
            // All its text selected already: next the block it is in, then every block.
            var cell = _activeEdit.Cell is not null || _activeEdit.Page is { In.Count: > 0 };
            var i = _current;
            CommitBlockEdit();
            _selectAnchor = cell ? i : 0;
            _current = cell ? i : _blockMap.Count - 1;
            if (_doc?.SourceText == _panelSource)
            {
                FocusBlock(_current, bringIntoView: cell);
                Select(_selectAnchor);
            }
            else _refocusCurrent = true;
            e.Handled = true;
        }
        else if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None && BackAtStart())
            e.Handled = true;
        else if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && edit is { Live: true, Page.Layout: ListItemLayout })
        {
            MoveItem(edit, back: e.KeyModifiers == KeyModifiers.Shift);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && _activeEdit.Cell is { } cell)
        {
            MoveFromCell(cell, vertical: false, e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None
                 && _activeEdit.Editor.TextArea.Selection.IsEmpty)
            _caretBeforeArrow = _activeEdit.Editor.CaretOffset;
    }

    // Where the caret was before an arrow key: an arrow that can't move it leaves the block.
    private int? _caretBeforeArrow;

    /// <summary>After the editor's own handling: an arrow at the edge of a text (or a table cell) goes on to the one beside it.</summary>
    private void OnBlockEditArrow(object? sender, KeyEventArgs e)
    {
        var before = _caretBeforeArrow;
        _caretBeforeArrow = null;
        if (before is null || _activeEdit is not { } edit || edit.Editor.CaretOffset != before) return;
        var step = e.Key is Key.Up or Key.Left ? -1 : 1;
        if (edit.Cell is { } cell)
            MoveFromCell(cell, vertical: e.Key is Key.Up or Key.Down, step);
        else if (!OpenTextBeside(edit, step) && !LeaveBlock(step))
            return;
        e.Handled = true;
    }

    /// <summary>On to the next or the previous text of the same block. False at its last or first one.</summary>
    private bool OpenTextBeside(BlockEditState edit, int step)
    {
        if (edit.Page is null || _current >= _blockMap.Count) return false;
        var (vis, block) = _blockMap[_current];
        if (TextsOf(vis, block).ElementAtOrDefault(edit.Number + step) is not { } next || SliceOf(block) is not (int start, _)) return false;
        _pendingReentry = new(start, Caret: new(step > 0 ? next.Start : next.End));
        CommitBlockEdit();
        return true;
    }

    /// <summary>Shift+Enter: a line break that shows on the page. Not in a heading or a Markdown cell, which are one line.</summary>
    private void BreakLine(BlockEditState edit)
    {
        if (_doc is null || edit.Page?.Layout is HeadingLayout or TitleLayout || edit.Cell is not null && _doc.IsMarkdown) return;
        var (text, start, end) = (edit.Editor.Document, edit.Editor.SelectionStart, edit.Editor.SelectionStart + edit.Editor.SelectionLength);
        while (end < text.TextLength && text.GetCharAt(end) == ' ') end++; // none at the start of a line
        var mark = _doc.IsMarkdown ? "\\" : start > 0 && text.GetCharAt(start - 1) == ' ' ? "+" : " +";
        mark += "\n" + edit.Page?.Prefix;
        text.Replace(start, end - start, mark);
        edit.Editor.CaretOffset = start + mark.Length;
    }

    /// <summary>A new paragraph or item one has typed no words of one's own in yet.</summary>
    private static bool NotBegun(BlockEditState edit) =>
        edit.NewParagraph is not null && edit.Editor.Text.Trim() is "" or BlockSnippets.Paragraph or BlockSnippets.ListItem;

    /// <summary>Enter in a text: two of them, the words after the caret opening in the second. At the start of a
    /// paragraph, a new one above; at the end, one below. In an item, a new item.</summary>
    private bool SplitBlock()
    {
        if (_doc is null || _activeEdit is not { Cell: null, Page: { } page } edit || _current >= _blockMap.Count) return false;
        // The title is one line: Enter goes on below it.
        if (page.Layout is TitleLayout title)
        {
            if (WholeBlock(_current) is not var (titleStart, titleLength)) return false;
            var below = InsertionPoint(title, titleStart + titleLength) + AsInDocument(edit.Editor.Text).Length - edit.Length;
            CommitBlockEdit(changesFollow: true);
            OpenNewParagraph(below);
            return true;
        }
        if (page.Layout is not (ParagraphLayout or HeadingLayout or ListItemLayout)) return false;
        if (page.In.Count == 0 && edit.Editor.TextArea.Selection.IsEmpty && edit.Assist?.SmartEnter() == true)
            return true; // a fence or a list item typed in: Enter's own job
        if (edit.Editor.Text.Split('\n').Any(l => (_doc.IsMarkdown ? MarkdownSyntax.Classify(l.TrimEnd('\r')) : AsciiDocSyntax.Classify(l.TrimEnd('\r')))
                is [{ Kind: SyntaxKind.Delimiter }]))
            return false; // a code block or table put in from the / menu: a line of it
        var untouched = NotBegun(edit);
        if (!untouched && edit.Editor.SelectionLength > 0) edit.Editor.SelectedText = "";
        var caret = edit.Start + AsInDocument(edit.Editor.Text[..edit.Editor.CaretOffset]).Length;
        if (page.Layout is ListItemLayout)
        {
            if (untouched || string.IsNullOrWhiteSpace(edit.Editor.Text))
            {
                LeaveItem(edit);
                return true;
            }
            var (source, end) = WithWords(edit);
            if (PageTextEditing.SplitItem(source, edit.Start, caret, end, _doc.IsMarkdown, BlockSnippets.ListItem) is not var (text, at)) return false;
            ChangeAround(edit, text, at, begun: string.CompareOrdinal(text, at, BlockSnippets.ListItem, 0, BlockSnippets.ListItem.Length) != 0);
            return true;
        }
        if (page.In.Count > 0)
        {
            if (untouched)
            {
                // Left as it was: it goes, and one below the quote or the note comes.
                if (EndOfBlock(_current) is not int below) return false;
                var (with, without) = (_doc.SourceText, edit.NewParagraph!);
                CancelBlockEdit(quiet: true);
                OpenNewParagraph(below - (with.Length - without.Length));
                return true;
            }
            var (source, end) = WithWords(edit);
            var (text, at) = PageTextEditing.SplitParagraph(source, edit.Start, caret, end, page.Prefix,
                attached: !_doc.IsMarkdown && page.In[^1] is ListItemLayout, BlockSnippets.Paragraph);
            ChangeAround(edit, text, at, begun: string.CompareOrdinal(text, at, BlockSnippets.Paragraph, 0, BlockSnippets.Paragraph.Length) != 0);
            return true;
        }
        if (untouched) return true; // not a second one after it
        var words = AsInDocument(edit.Editor.Text);
        var before = words[..(caret - edit.Start)].TrimEnd();
        var after = words[(caret - edit.Start)..].TrimStart();
        if (before.Length == 0)
        {
            if (WholeBlock(_current) is not { } whole) return false;
            CommitBlockEdit(changesFollow: true);
            OpenNewParagraph(whole.Start);
        }
        else if (after.Length == 0)
        {
            WithWords(edit);
            if (EndOfBlock(_current) is not int end) return false;
            CommitBlockEdit(changesFollow: true);
            OpenNewParagraph(end);
        }
        else
        {
            var blank = AsInDocument("\n\n");
            var (source, end) = WithWords(edit);
            ChangeAround(edit, source[..edit.Start] + before + blank + after + source[end..], edit.Start + before.Length + blank.Length);
        }
        return true;
    }

    /// <summary>Where block <paramref name="i"/> ends in the source of now, what its range leaves out included: the
    /// closing marks of a heading, the last lines of a list.</summary>
    private int? EndOfBlock(int i)
    {
        if (_doc is null || WholeBlock(i) is not var (start, length)) return null;
        var (vis, block) = _blockMap[i];
        var end = Math.Max(start + length, TextsOf(vis, block).Select(t => t.End).LastOrDefault());
        return block is HeadingLayout ? _doc.SourceText.IndexOf('\n', end) is var line and >= 0 ? line : _doc.SourceText.Length : end;
    }

    /// <summary>The document's text with what is typed in <paramref name="edit"/>, which is written to it: a step to undo
    /// before the one that follows. Nothing of a new paragraph emptied again.</summary>
    private (string Text, int End) WithWords(BlockEditState edit)
    {
        WriteTyping();
        var typed = Typed(edit);
        return (_doc!.SourceText.Remove(edit.Start, edit.Length).Insert(edit.Start, typed), edit.Start + typed.Length);
    }

    /// <summary>The document becomes <paramref name="text"/>, what is open is left for what that has at <paramref name="at"/>.</summary>
    /// <param name="begun">False for a new paragraph or item there, its words there to be typed over.</param>
    private void ChangeAround(BlockEditState edit, string text, int at, bool begun = true)
    {
        if (_doc is null) return;
        var before = edit.NewParagraph ?? _doc.SourceText;
        var join = edit.NewParagraph is null ? UndoJoin.NewStep : text == edit.NewParagraph ? UndoJoin.UndoesLastStep : UndoJoin.WithLastStep;
        Close(edit);
        Freeze(edit);
        _selectAllOnNextEdit = !begun;
        _newParagraph = begun ? null : (before, text, at);
        _pendingReentry = new(at, Around: true);
        _doc.UnappliedEdit = null;
        _doc.ChangeSource(text, join);
        _mainVm?.RequestRender(immediate: true); // no pause before one can type in it
    }

    /// <summary>The open item one level back, or at the first one a paragraph, and the list in two.</summary>
    private void LeaveItem(BlockEditState edit)
    {
        var (text, end) = WithWords(edit);
        var words = text[edit.Start..end];
        var begun = !NotBegun(edit) && !string.IsNullOrWhiteSpace(words);
        if (!begun) (text, end) = (text[..edit.Start] + BlockSnippets.ListItem + text[end..], edit.Start + BlockSnippets.ListItem.Length); // without words it is no item
        var (now, at) = ListLevels.Move(text, edit.Start, 0, back: true, _doc!.IsMarkdown) is { Count: > 0 } edits
            ? PageTextEditing.Apply(text, edits, edit.Start)
            : PageTextEditing.ItemToParagraph(text, edit.Start, end, _doc.IsMarkdown, begun ? words : BlockSnippets.Paragraph);
        ChangeAround(edit, now, at, begun);
    }

    /// <summary>Tab and Shift+Tab: the open item one level in or back, the caret where it was.</summary>
    private void MoveItem(BlockEditState edit, bool back)
    {
        var caret = edit.Start + AsInDocument(edit.Editor.Text[..edit.Editor.CaretOffset]).Length;
        var (text, end) = WithWords(edit);
        var begun = !NotBegun(edit) && end > edit.Start;
        if (!begun) (text, caret) = (text[..edit.Start] + BlockSnippets.ListItem + text[end..], edit.Start);
        if (ListLevels.Move(text, edit.Start, 0, back, _doc!.IsMarkdown) is not { Count: > 0 } edits) return;
        var (now, at) = PageTextEditing.Apply(text, edits, caret);
        ChangeAround(edit, now, at, begun);
    }

    /// <summary>Backspace at the start of a text. An item moves back a level or leaves the list, a heading becomes a
    /// paragraph, a paragraph joins the text above, the caret where they meet; one alone in a quote or a note leaves it.
    /// Not for a paragraph with a title or anchor of its own.</summary>
    private bool BackAtStart()
    {
        if (_doc is null || _activeEdit is not { Cell: null, Live: true, Page: { } page } edit || edit.Editor.CaretOffset != 0
            || !edit.Editor.TextArea.Selection.IsEmpty || _current >= _blockMap.Count)
            return false;
        if (page.Layout is ListItemLayout)
        {
            LeaveItem(edit);
            return true;
        }
        if (page.Layout is HeadingLayout)
        {
            var (heading, headingEnd) = WithWords(edit);
            var (paragraph, at) = PageTextEditing.HeadingToParagraph(heading, edit.Start, headingEnd);
            ChangeAround(edit, paragraph, at);
            return true;
        }
        if (page.Layout is not ParagraphLayout) return false;
        if (page.In.Count > 0 && edit.Count == 1) return Unwrap(edit);
        if (page.In.Count == 0 && WholeBlock(_current)?.Start != edit.Start) return false;
        var above = page.In.Count > 0 ? TextsOf(_blockMap[_current].Vis, _blockMap[_current].Block).ElementAtOrDefault(edit.Number - 1)
            : _current > 0 ? TextsOf(_blockMap[_current - 1].Vis, _blockMap[_current - 1].Block).LastOrDefault() : null;
        if (above is null or { IsProse: false } or { Layout: TitleLayout } || !PageTextEditing.AreNeighbours(_doc.SourceText, above.End, edit.Start)) return false;
        var (text, _) = WithWords(edit);
        ChangeAround(edit, text[..above.End] + text[edit.Start..], above.End);
        return true;
    }

    /// <summary>The only paragraph of a quote, a note and the like out of it.</summary>
    private bool Unwrap(BlockEditState edit)
    {
        if (edit.Page is not { In: [var block] }) return false;
        var (text, _) = WithWords(edit);
        if (WholeBlock(_current) is null || SliceOf(block) is not (int start, _) || EndOfBlock(_current) is not int end) return false;
        (start, var length) = WithStyleLine(text, block, start, end - start);
        ChangeAround(edit, text.Remove(start, length).Insert(start, BlockConversion.TurnInto(text.Substring(start, length), BlockKind.Paragraph, _doc!.IsMarkdown)), start);
        return true;
    }

    /// <summary>A heading, a list, a quote or a block made of the open text, whose marker is on the page and not in the editor.
    /// False for what changes its words alone.</summary>
    private bool FormatOnPage(BlockEditState edit, FormatCommand? command, int level, (int Rows, int Columns)? table = null)
    {
        if (_doc is null || _activeEdit != edit || edit.Page is not { } page || command is { } look && TextFormatting.IsInline(look))
            return false;
        if (edit.Count == 1 && (command == FormatCommand.Quote && page.In is [QuoteLayout] || command == FormatCommand.Note && page.In is [AdmonitionLayout]))
            return Unwrap(edit);
        var item = page.Layout is ListItemLayout;
        if (page.Layout is ParagraphLayout && page.Prefix.Length == 0 && page.In is not [.., ListItemLayout]) return false; // its lines are all here
        var editor = edit.Editor;
        var from = edit.Start + AsInDocument(editor.Text[..editor.SelectionStart]).Length;
        var length = AsInDocument(editor.SelectedText).Length;
        var (text, end) = WithWords(edit);
        if (item && command == FormatCommand.Tick)
        {
            if (end == edit.Start) return true; // an item without words is none in AsciiDoc
            var (line, size) = PageTextEditing.ItemLine(text, edit.Start);
            if (Checkbox.Toggled(text.Substring(line, size)) is var (box, mark)) ChangeAround(edit, text.Remove(line + box, 1).Insert(line + box, mark.ToString()), from);
            return true;
        }
        if (item && command is FormatCommand.BulletedList or FormatCommand.NumberedList)
        {
            var texts = TextsOf(_blockMap[_current].Vis, _blockMap[_current].Block);
            var numbered = command == FormatCommand.NumberedList;
            if (texts.ElementAtOrDefault(edit.Number)?.In is not [.., ListLayout list]) return true;
            if (list.Ordered == numbered)
            {
                LeaveList();
                return true;
            }
            var items = texts.Where(t => t.Layout is ListItemLayout).ToList();
            var changes = PageTextEditing.ChangeList(text,
                [.. items.Where(t => t.In[^1] == list).Select(t => (t.Start, texts.Where(n => n == t || n.In.Contains(t.Layout)).Max(n => n.End)))],
                [.. items.Where(t => t.In[^1] != list && t.In.Contains(list)).Select(t => t.Start)],
                [.. items.Where(t => page.In.Contains(t.Layout) || texts[edit.Number].In.Contains(t.Layout)).Select(t => t.Start)], numbered, _doc.IsMarkdown);
            var (now, at) = PageTextEditing.Apply(text, changes, from);
            ChangeAround(edit, now, at);
            return true;
        }
        var (made, to) = PageTextEditing.Format(text, edit.Start, end, (from, length), (page.Layout as HeadingLayout)?.Level + 1 ?? 0, item, _doc.IsMarkdown, command, level, table);
        ChangeAround(edit, made, to);
        return true;

        void LeaveList()
        {
            var (now, at) = PageTextEditing.ItemToParagraph(text, edit.Start, end, _doc.IsMarkdown, text[edit.Start..end]);
            ChangeAround(edit, now, at + from - edit.Start);
        }
    }

    /// <summary>Applies the open edit and opens the block beside it, a table at its first or last cell.
    /// Past the last block, a new paragraph. False at the top of the document.</summary>
    private bool LeaveBlock(int step)
    {
        if (_doc is null || _activeEdit is not { } edit) return false;
        var target = Beside(_current, step);
        if (target < 0) return false;
        if (target >= _blockMap.Count)
        {
            // Not a second one after a new paragraph left as it was.
            if (edit is { Cell: null, Page.In: [] } && edit.Editor.Text.Trim() == BlockSnippets.Paragraph) return false;
            CommitBlockEdit(changesFollow: true);
            OpenNewParagraph(_doc.SourceText.Length);
            return true;
        }
        var block = _blockMap[target].Block;
        // Opened like a click on another block: at once, or after the applied change's re-render.
        _pendingReentry = SliceOf(block) is not (int s, _) ? null
            : block is TableLayout table && EdgeCell(table, step) is var (r, c) ? new Reentry(s, r, c, AtEnd: step < 0)
            : new Reentry(s, AtEnd: step < 0);
        _current = target;
        CommitBlockEdit();
        if (_pendingReentry is null && _activeEdit is null) FocusBlock(target); // a block from an included file
        return true;
    }

    /// <summary>The cell an arrow enters a table by: the first one going down, the last one going up.</summary>
    private static (int Row, int Cell)? EdgeCell(TableLayout table, int step)
    {
        var rows = Enumerable.Range(0, table.Rows.Count).Where(r => table.Rows[r].Cells.Count > 0);
        if (!rows.Any()) return null;
        var row = step > 0 ? rows.First() : rows.Last();
        return (row, step > 0 ? 0 : table.Rows[row].Cells.Count - 1);
    }

    /// <summary>From the open cell to the one beside it: along the rows (Tab, Left, Right) or up and
    /// down a column (Up, Down). Past the table's first or last cell, on to the block beside it.</summary>
    private void MoveFromCell((int Row, int Cell) from, bool vertical, int step)
    {
        if (_doc is null || _current >= _blockMap.Count || _blockMap[_current].Block is not TableLayout table) return;
        var rows = table.Rows;
        var (r, c) = (from.Row, from.Cell + step);
        if (vertical)
        {
            if (TableStructure.CellAcross([.. rows.Select(row => (IReadOnlyList<(int, int)>)[.. row.Cells.Select(cell => (cell.ColSpan, cell.RowSpan))])],
                    from, step) is not { } across)
            {
                LeaveBlock(step);
                return;
            }
            (r, c) = across;
        }
        else if (c < 0 || c >= rows[r].Cells.Count)
        {
            do r += step; while (r >= 0 && r < rows.Count && rows[r].Cells.Count == 0); // rows all spanned from above
            if (r < 0 || r >= rows.Count)
            {
                LeaveBlock(step);
                return;
            }
            c = step > 0 ? 0 : rows[r].Cells.Count - 1;
        }
        if (SliceOf(table) is not (int s, _)) return;
        _pendingReentry = new(s, r, c, AtEnd: step < 0);
        CommitBlockEdit();
    }

    /// <summary>Applies the open cell and adds a row below it, then opens the new row's first cell.</summary>
    private bool AddRowBelow(int row)
    {
        if (_doc is null || _current >= _blockMap.Count
            || SliceOf(_blockMap[_current].Block) is not (int s, _)
            || !TableEditAtCell(TableOp.RowBelow))
            return false;
        _pendingReentry = new(s, row + 1, 0);
        _mainVm?.RequestRender(immediate: true);
        return true;
    }

    /// <summary>Puts a new paragraph after source offset <paramref name="end"/> and opens it, its placeholder selected.</summary>
    private void OpenNewParagraph(int end)
    {
        if (_doc is null) return;
        var text = _doc.SourceText;
        end = Math.Clamp(end, 0, text.Length);
        // Where BlockInsertion.Join puts it: one blank line after the text before.
        var before = text.AsSpan(0, end).TrimEnd("\r\n").Length;
        var at = before == 0 ? 0 : before + AsInDocument("\n\n").Length;
        var after = BlockInsertion.InsertAfter(text, end, BlockSnippets.Paragraph);
        _selectAllOnNextEdit = true;
        _pendingReentry = new(at);
        _newParagraph = (text, after, at);
        _doc.SourceText = after;
        _mainVm?.RequestRender(immediate: true); // no pause before one can type in it
    }

    private void OnBlockEditLostFocus(object? sender, RoutedEventArgs e)
    {
        // Defer one dispatcher tick so the keystroke/click that moved focus
        // finishes processing before the editor is torn down. After the
        // tick, skip the commit when focus merely moved WITHIN the inline
        // editor host. (Apply and Cancel, on the block and in the toolbar, never take the
        // keyboard, so pressing them doesn't commit here first.)
        Dispatcher.UIThread.Post(() =>
        {
            var edit = _activeEdit;
            if (edit is null) return;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            if (focused is not null && IsAncestorOrSelf(edit.Host, focused)) return;
            // The editor's right-click menu holds the keyboard while it is open, and so does the menu of looks.
            if (focused?.FindAncestorOfType<ContextMenu>(includeSelf: true) is not null) return;
            if (focused?.FindAncestorOfType<MenuFlyoutPresenter>(includeSelf: true) is { } menu && menu.Classes.Contains(Toolbar.LooksClass)) return;
            CommitBlockEdit();
        });
    }

    /// <summary>A block editor's text as the commit writes it: an editor of one line breaks lines
    /// the system's way, the document its own.</summary>
    private string AsInDocument(string editorText) =>
        editorText.ReplaceLineEndings(BlockInsertion.NewLine(_doc?.SourceText ?? ""));

    /// <summary>What <paramref name="edit"/> holds now; not touched, as the document has it, whatever its line ends.</summary>
    private string Typed(BlockEditState edit) => edit.Editor.Text is var text && text == edit.Slice ? text : AsInDocument(text);

    /// <summary>What was typed in the open text since the last pause goes into the document; the text stays open.</summary>
    private void WriteTyping()
    {
        if (_activeEdit is not { Live: true } edit || _doc is null) return;
        var typed = Typed(edit);
        if (typed == edit.Slice)
        {
            _doc.TypingDropped();
            return;
        }
        if (edit.NewParagraph is not null && string.IsNullOrWhiteSpace(typed)) return; // not begun yet: Esc takes it back
        var join = edit.NewParagraph is null ? UndoJoin.NewStep : UndoJoin.WithLastStep; // one undo step with the paragraph
        var text = _doc.SourceText.Remove(edit.Start, edit.Length).Insert(edit.Start, typed);
        (edit.Slice, edit.Source, edit.NewParagraph) = (typed, text, null);
        _doc.UnappliedEdit = null;
        _doc.ChangeSource(text, join);
    }

    /// <summary>The document changed under the open text, by an undo or from the disk: the text takes what is its
    /// own of it. What it now shares with a block beside it, it shows until the page is drawn and the caret's block opens.</summary>
    private void TakeOutsideChange(BlockEditState edit)
    {
        if (_doc is null) return;
        var now = _doc.SourceText;
        var (from, oldEnd, newEnd) = BlockSourceEditing.Difference(edit.Source, now);
        var (moved, end) = (newEnd - oldEnd, edit.Start + edit.Length);
        (edit.Source, edit.NewParagraph) = (now, null);
        if (from > end || oldEnd <= edit.Start && from < edit.Start)
        {
            if (from <= end) edit.Start += moved;
            if (Typed(edit) == edit.Slice) return;
            _doc.IsDirty = true; // typed, and not written yet
            _doc.UnappliedEdit = new(now, edit.Start, edit.Length, edit.Editor.Text);
            return;
        }
        edit.Start = Math.Min(from, edit.Start);
        edit.Slice = now[edit.Start..(Math.Max(oldEnd, end) + moved)];
        if (string.IsNullOrWhiteSpace(edit.Slice) && edit.Cell is null) // undone away: on to the end of the text above
            (edit.Start, edit.Slice) = (now.AsSpan(0, edit.Start).TrimEnd().Length, "");
        var (at, shownEnd, newShownEnd) = BlockSourceEditing.Difference(edit.Editor.Text, edit.Slice);
        edit.Editor.Document.Replace(at, shownEnd - at, edit.Slice[at..newShownEnd]);
        edit.Editor.CaretOffset = Math.Clamp(newEnd - edit.Start, 0, edit.Editor.Document.TextLength);
    }

    private void Close(BlockEditState edit)
    {
        edit.Host.RemoveHandler(InputElement.KeyDownEvent, OnBlockEditKeyDown);
        edit.Host.RemoveHandler(InputElement.KeyDownEvent, OnBlockEditArrow);
        edit.Host.LostFocus -= OnBlockEditLostFocus;
        _activeEdit = null;
    }

    /// <summary>A closed editor stays as it is until the page is drawn again, which replaces it.</summary>
    private void Freeze(BlockEditState edit)
    {
        edit.Editor.IsReadOnly = true;
        _frozenEditSlot = SlotOf(edit);
        edit.Host.AddHandler(InputElement.TextInputEvent, (_, e) =>
        {
            if (_pendingReentry is not null) _typedAhead += e.Text;
        }, RoutingStrategies.Tunnel);
    }

    /// <param name="changesFollow">The caller goes on to change the document: the closed editor stays until that is on the page.</param>
    private void CommitBlockEdit(bool changesFollow = false)
    {
        var edit = _activeEdit;
        if (edit is null || _doc is null) return;
        Close(edit);

        var newSlice = Typed(edit);
        var (action, s, len) = BlockSourceEditing.DecideCommit(
            _doc.SourceText, edit.Start, edit.Length, edit.Slice, newSlice);
        // An AsciiDoc item has words, or is none: one emptied goes, if nothing is nested in it.
        if (action != BlockSourceEditing.CommitAction.Abort && !_doc.IsMarkdown && string.IsNullOrWhiteSpace(newSlice)
            && edit.Page is { Layout: ListItemLayout { Blocks.Count: 0 } })
        {
            (s, len) = PageTextEditing.ItemLine(_doc.SourceText, edit.Start);
            (action, newSlice) = (BlockSourceEditing.CommitAction.Replace, "");
        }

        if (action == BlockSourceEditing.CommitAction.Replace)
        {
            Freeze(edit); // until the render that the splice below asks for
            // A new paragraph's text: one undo step with the paragraph.
            _doc.ChangeSource(_doc.SourceText.Remove(s, len).Insert(s, newSlice),
                edit.NewParagraph is null ? UndoJoin.NewStep : UndoJoin.WithLastStep);
            if (_mainVm is not null) _mainVm.StatusText = edit.Live ? Strings.Ready : Strings.StatusBlockUpdated;
            if (_mainVm?.SelectedDocument == _doc) _mainVm.RequestRender(immediate: true); // closed: no more keys to wait for
            _rebuildPending = false; // the splice's own re-render rebuilds the panel

            // Shift a queued re-entry for the splice: a block above the edit is
            // unchanged; one below moves by the length delta. Consumed once the
            // re-render rebuilds the block map (see UpdatePreview).
            if (_pendingReentry is { } p)
            {
                int Shifted(int offset) => BlockSourceEditing.ShiftOffsetForSplice(offset, s, len, newSlice.Length);
                _pendingReentry = p with { Start = Shifted(p.Start), Caret = p.Caret is { } at ? at with { Offset = Shifted(at.Offset) } : null };
            }
        }
        else if (edit.Live && !changesFollow && _doc.SourceText != _panelSource)
        {
            // Written at a pause, and not on the page yet: that waited for the text to close, or its render is on the way.
            Freeze(edit);
            if (_mainVm is not null) _mainVm.StatusText = Strings.Ready;
            if (_rebuildPending && _doc.RenderedSource == _doc.SourceText) UpdatePreview(_doc, reuseBlocks: true);
            else if (_mainVm?.SelectedDocument == _doc) _mainVm.RequestRender(immediate: true);
        }
        else
        {
            if (changesFollow) Freeze(edit);
            else edit.Restore();
            _doc.TypingDropped();
            if (_mainVm is not null)
                _mainVm.StatusText = action == BlockSourceEditing.CommitAction.Abort
                    ? Strings.StatusEditDiscarded
                    : Strings.Ready;

            // No source change → no re-render to host the re-entry; open the
            // queued target now against the still-current block map — unless
            // a postponed rebuild runs now, whose layout pass consumes it.
            if (changesFollow) return;
            if (_rebuildPending)
                UpdatePreview(_doc);
            else if (_pendingReentry is { } p)
            {
                _pendingReentry = null;
                ConsumeReentry(p);
            }
        }
    }

    /// <summary>Open the queued chain-re-entry target: re-find its block by
    /// editor offset, then open the whole block or the specific table cell.</summary>
    private void ConsumeReentry(Reentry req)
    {
        var target = req.Around ? _blockMap.Where(b => Holds(b.Block, req.Start, _doc?.SourceText ?? "", _astToEditor)).Select(b => ((Control, BlockLayout)?)b).FirstOrDefault()
            : FindBlockByEditorStart(req.Start);
        if (target is not var (vis, block))
        {
            _typedAhead = "";
            return;
        }

        if (_mainVm?.EditorMode == EditorMode.Split && _doc is not null && !req.Around)
        {
            // The click that queued this block jumps the source pane to it too.
            var text = _doc.SourceText;
            var at = Math.Clamp(req.Start, 0, text.Length);
            var lineStart = at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
            var y = vis.TranslatePoint(default, PreviewScroll)?.Y ?? 0;
            SourceLineClicked?.Invoke(text.AsSpan(0, lineStart).Count('\n'), at - lineStart, y);
        }
        var caret = req.Caret ?? (req.Around ? new(req.Start) : req.AtEnd ? new(int.MaxValue) : (Place?)null);
        var opened = block is TableLayout tbl && CellAt(req, tbl) is var (row, cell) ? EnterCellEditByIndex(vis, tbl, row, cell, caret)
            : (block is not TableLayout || req.Around) && EnterBlockEdit(vis, block, caret);
        if (opened) return;
        // A block it can't open (from an included file) is stopped on instead.
        _typedAhead = "";
        FocusBlock(_blockMap.FindIndex(b => b.Vis == vis));
    }

    /// <summary>The cell to open, or the one around the caret: none where a table's own lines were typed.</summary>
    private (int Row, int Cell)? CellAt(Reentry req, TableLayout table)
    {
        if (req.Cell >= 0) return (req.Row, req.Cell);
        if (!req.Around) return null;
        for (var r = 0; r < table.Rows.Count; r++)
            for (var c = 0; c < table.Rows[r].Cells.Count; c++)
                if (Holds(CellSlice(table, r, c), req.Start)) return (r, c);
        return null;
    }

    /// <summary>Locate the block in the current map whose editor slice starts at
    /// <paramref name="editorStart"/> (exact, else within a couple of chars to
    /// absorb mapping rounding). Null if none qualifies.</summary>
    private (Control Vis, BlockLayout Block)? FindBlockByEditorStart(int editorStart)
    {
        if (_doc is null) return null;

        (Control, BlockLayout)? best = null;
        var bestDelta = int.MaxValue;
        foreach (var (vis, block) in _blockMap)
        {
            if (SliceOf(block) is not (int s, _))
                continue;
            var d = Math.Abs(s - editorStart);
            if (d < bestDelta) { bestDelta = d; best = (vis, block); }
        }
        return bestDelta <= 2 ? best : null;
    }

    /// <summary>A table edit from the open cell editor: keep the cell's text,
    /// then edit the table around it.</summary>
    private bool TableEditAtCell(TableOp op)
    {
        if (_activeEdit is not { } edit || _doc is null) return false;
        var typed = AsInDocument(edit.Editor.Text);
        CommitBlockEdit(changesFollow: true); // the splice starts where the cell's text did
        // A commit refused because the text changed meanwhile leaves the offset stale.
        var at = _doc.SourceText.AsSpan(Math.Min(edit.Start, _doc.SourceText.Length));
        if ((at.StartsWith(typed) || at.StartsWith(edit.Slice)) && TableEditAt(edit.Start, op)) return true;
        if (_doc.RenderedSource == _doc.SourceText) UpdatePreview(_doc, reuseBlocks: true); // no change follows after all
        return false;
    }

    /// <summary>Edit the table around a source offset. False when the table can't take it.</summary>
    private bool TableEditAt(int offset, TableOp op, int times = 1)
    {
        if (_doc is null) return false;
        if (TableEditing.Apply(op, _doc.SourceText, offset, _doc.IsMarkdown, times) is { } e)
        {
            _doc.SourceText = _doc.SourceText.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
            if (_mainVm is not null) _mainVm.StatusText = CompletionController.TableDone(op);
            return true;
        }
        if (_mainVm is not null)
            _mainVm.StatusText = op >= TableOp.MoveRowUp ? Strings.StatusTableCannotMoveOrSort : Strings.StatusEditTableSourceForLayout;
        return false;
    }

    /// <param name="quiet">Something follows: no word of it in the status bar.</param>
    private void CancelBlockEdit(bool quiet = false)
    {
        var edit = _activeEdit;
        if (edit is null) return;
        Close(edit);
        edit.Restore();
        _doc?.TypingDropped();
        // A new paragraph never applied goes again, and the keyboard back to the block above it.
        if (edit.NewParagraph is { } before && _doc is not null && _doc.SourceText == edit.Source)
        {
            if (edit.Page is not { In.Count: > 0 }) _current = Math.Max(0, _current - 1);
            _doc.ChangeSource(before, UndoJoin.UndoesLastStep);
        }
        if (quiet) return;
        if (_mainVm is not null) _mainVm.StatusText = Strings.StatusEditCancelled;
        if (_rebuildPending && _doc is not null)
            UpdatePreview(_doc);
    }

    /// <summary>True when the block map's source ranges still index the current
    /// text; otherwise reports that the preview is catching up.</summary>
    private bool PanelIsCurrent()
    {
        if (_doc is not null && _doc.SourceText == _panelSource) return true;
        if (_mainVm is not null) _mainVm.StatusText = Strings.StatusPreviewUpdating;
        return false;
    }

    // A block moved or deleted from the keyboard: the keyboard goes to block _current once the page is rendered again.
    private bool _refocusCurrent;

    // Ctrl+/ in an open edit: the edit applied, the Turn into menu once the block is rendered again.
    private bool _turnIntoAfterRender;

    // Ctrl+/: the / key wherever the layout puts it. With Ctrl held, Windows reports no "/" for
    // Shift+7, where German, Swiss, Italian, Spanish and Nordic keyboards have it: Ctrl+Shift+7 too.
    private static bool IsTurnIntoKey(KeyEventArgs e) => CommandKey.AsWritten(e.KeyModifiers) is var mods
        && mods.HasFlag(KeyModifiers.Control) && !mods.HasFlag(KeyModifiers.Alt)
        && (e.Key is Key.Oem2 or Key.Divide || e.KeySymbol == "/"
            || e.Key == Key.D7 && mods == (KeyModifiers.Control | KeyModifiers.Shift));

    private static bool CanTurn(BlockLayout block) =>
        block is ParagraphLayout or HeadingLayout or ListLayout or QuoteLayout or CodeBlockLayout or AdmonitionLayout;

    /// <summary>Ctrl+/: what block <paramref name="i"/> can be turned into, in a menu on it. An open
    /// edit is applied first, and the menu shown once the block is rendered again.</summary>
    private bool ShowTurnIntoMenu(int i)
    {
        if (_doc is null || i < 0 || i >= _blockMap.Count || !CanTurn(_blockMap[i].Block)) return false;
        if (_activeEdit is not null)
        {
            CommitBlockEdit();
            if (_doc.SourceText != _panelSource)
            {
                _refocusCurrent = _turnIntoAfterRender = true;
                return true;
            }
            FocusBlock(i);
        }
        var vis = _blockMap[i].Vis;
        OpenAtBlock(new ContextMenu { ItemsSource = TurnIntoItems(() => _blockMap.FindIndex(b => b.Vis == vis)) }, vis);
        return true;
    }

    private List<Control> TurnIntoItems(Func<int> index)
    {
        var items = new List<Control> { Cmd(Strings.InsertParagraph, () => TurnBlockInto(index(), BlockKind.Paragraph)) };
        for (var level = 1; level <= 6; level++)
        {
            var kind = BlockKind.Heading1 + (level - 1);
            items.Add(Cmd(string.Format(Strings.FormatHeading, level), () => TurnBlockInto(index(), kind)));
        }
        items.Add(Cmd(Strings.InsertBulletedList, () => TurnBlockInto(index(), BlockKind.BulletedList)));
        items.Add(Cmd(Strings.InsertNumberedList, () => TurnBlockInto(index(), BlockKind.NumberedList)));
        items.Add(Cmd(Strings.FormatQuote, () => TurnBlockInto(index(), BlockKind.Quote)));
        items.Add(Cmd(Strings.InsertCodeBlock, () => TurnBlockInto(index(), BlockKind.CodeBlock)));
        items.Add(Cmd(Strings.InsertNote, () => TurnBlockInto(index(), BlockKind.Note)));
        return items;
    }

    /// <summary>Block <paramref name="i"/> as another kind, its words kept; a heading turned into its own
    /// level, a paragraph again. The keyboard stays on it. False for a block that can't be.</summary>
    private bool TurnBlockInto(int i, BlockKind kind)
    {
        if (_doc is null || i < 0 || i >= _blockMap.Count || !CanTurn(_blockMap[i].Block) || !PanelIsCurrent())
            return false;
        var block = _blockMap[i].Block;
        if (SliceOf(block) is not (int start, int length))
        {
            if (_mainVm is not null) _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
            return false;
        }
        var text = _doc.SourceText;
        if (kind is >= BlockKind.Heading1 and <= BlockKind.Heading6 && block is HeadingLayout
            && HeadingMarker().Match(text.Substring(start, length)).Groups[1].Length == kind - BlockKind.Heading1 + 1)
            kind = BlockKind.Paragraph;
        if (block is HeadingLayout) length = HeadingEnd(text, start + length) - start;
        (start, length) = WithStyleLine(text, block, start, length);
        _current = i;
        _refocusCurrent = true;
        _doc.SourceText = text.Remove(start, length).Insert(start, BlockConversion.TurnInto(text.Substring(start, length), kind, _doc.IsMarkdown, BlockInsertion.NewLine(text)));
        return true;
    }

    [GeneratedRegex(@"^(=+|#{1,6})[ \t]+")]
    private static partial Regex HeadingMarker();

    /// <summary>A code block's, a quote's or a note's style line ([source,python]) goes with its old kind.</summary>
    private static (int Start, int Length) WithStyleLine(string text, BlockLayout block, int start, int length)
    {
        if (block is not (CodeBlockLayout or QuoteLayout or AdmonitionLayout or ExampleLayout or SidebarLayout) || start < 2) return (start, length);
        var above = text.LastIndexOf('\n', start - 2) + 1;
        var line = text.AsSpan(above, start - 1 - above).Trim();
        return line.StartsWith("[") && !line.StartsWith("[[") && line.EndsWith("]") ? (above, length + start - above) : (start, length);
    }

    /// <summary>Where a heading's line ends: its range leaves out the marks that close it ("## Title ##").</summary>
    internal static int HeadingEnd(string text, int end) =>
        end > 0 && text[end - 1] == '\n' ? end // a range that took its line break: the next line is not the heading's
        : text.IndexOf('\n', end) is var line and >= 0 ? line > end && text[line - 1] == '\r' ? line - 1 : line : text.Length;

    /// <summary>Block <paramref name="i"/>'s source with the title and attribute lines above it,
    /// or null (said in the status bar) when the page can't change it.</summary>
    private (int Start, int Length)? WholeBlock(int i)
    {
        if (_doc is null || i < 0 || i >= _blockMap.Count || _activeEdit is null && !PanelIsCurrent()) return null;
        var text = _doc.SourceText;
        if (SliceOf(_blockMap[i].Block) is not (int s, int len))
        {
            if (_mainVm is not null) _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
            return null;
        }
        if (_activeEdit is { } open && i == _current && _panelSource is not null)
        {
            // What is typed in it is not in its range yet, and a line break that ended it when the page was drawn never is.
            s = Math.Min(s, open.Start);
            len = Math.Max(len + text.Length - _panelSource.Length, open.Start + open.Length - s);
        }
        if (_blockMap[i].Block is HeadingLayout) len = HeadingEnd(text, s + len) - s;
        if (_doc.IsMarkdown) return (s, len); // no such lines; one may be a paragraph of its own
        var above = i > 0 && SliceOf(_blockMap[i - 1].Block) is (int ps, int pl) ? ps + pl : 0;
        return BlockSourceEditing.WithHeader(text, s, len, above);
    }

    // Block i, or the selected blocks when i is the one the keyboard is on.
    private (int First, int Last) BlocksAt(int i) => Selection is { } s && i >= s.First && i <= s.Last ? s : (i, LastWith(i));

    /// <summary>Moves block <paramref name="i"/> one block of the page up (-1) or down (1). A folded section goes past whole sections.</summary>
    private bool MovePast(int i, int step)
    {
        var (first, last) = BlocksAt(i);
        var to = step < 0 ? Beside(first, -1) : LastWith(last + 1);
        if (step < 0) while (to >= 0 && !EndsFold(last, to)) to--;
        else while (to < _blockMap.Count && !EndsFold(last, to + 1)) to++;
        return to >= 0 && MoveBlock(i, step < 0 ? to - first : to - last);
    }

    /// <param name="step">How many blocks it goes past, up when negative.</param>
    private bool MoveBlock(int i, int step)
    {
        var (first, last) = BlocksAt(i);
        var other = step < 0 ? first + step : last + step;
        if (_doc is null || other < 0 || other >= _blockMap.Count || StaysOnTop(Math.Min(first, other))
            || Blocks(first, last) is not { } moved || (step < 0 ? Blocks(other, first - 1) : Blocks(last + 1, other)) is not { } passed)
            return false;
        var (a, b) = step < 0 ? (passed, moved) : (moved, passed);
        if (a.Start + a.Length > b.Start) return false; // ranges that overlap can't be swapped
        _current += step;
        if (_selectAnchor >= 0) _selectAnchor += step;
        _doc.SourceText = BlockSourceEditing.SwapSlices(_doc.SourceText, a, b);
        return true;
    }

    private bool DuplicateBlock(int i)
    {
        var (first, last) = BlocksAt(i);
        if (_doc is null || StaysOnTop(first) || Blocks(first, last) is not { } range) return false;
        var text = _doc.SourceText;
        var blank = AsInDocument("\n\n");
        // Each block of the copy without its ID: the document mustn't hold one twice.
        var copy = _doc.IsMarkdown ? text.Substring(range.Start, range.Length)
            : string.Join(blank, Enumerable.Range(first, last - first + 1).Select(k => WholeBlock(k)).OfType<(int Start, int Length)>()
                .Select(b => BlockSourceEditing.WithoutBlockId(text.Substring(b.Start, b.Length))));
        ClearSelection();
        _doc.SourceText = text.Insert(range.Start + range.Length, blank + copy);
        return true;
    }

    private bool DeleteBlock(int i)
    {
        var (first, last) = BlocksAt(i);
        if (_doc is null || Blocks(first, last) is not { } range) return false;
        _current = Math.Max(0, Math.Min(first, _blockMap.Count - 1 - (last - first + 1))); // the block below, or above the last one
        ClearSelection();
        _doc.SourceText = BlockSourceEditing.DeleteSlice(_doc.SourceText, range.Start, range.Length);
        return true;
    }

    /// <summary>Ctrl+V on a block: the clipboard's text, or an image alone on it, as new blocks after it,
    /// the keyboard on the first. The image is saved beside the document; formatted text becomes AsciiDoc.</summary>
    private bool PasteBlocks(int i, bool textOnly = false)
    {
        i = LastWith(i);
        if (_doc is null || WholeBlock(i) is not { } after || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return false;
        _current = i;
        PasteAfter(_doc, clipboard, InsertionPoint(_blockMap[i].Block, after.Start + after.Length), textOnly);
        return true;
    }

    private async void PasteAfter(DocumentViewModel doc, IClipboard clipboard, int end, bool textOnly)
    {
        void Status(string text) { if (_mainVm is not null) _mainVm.StatusText = text; }
        try
        {
            var before = doc.SourceText;
            string? pasted;
            PastedHtml.Result? formatted = null;
            if (await PastedImage.OnlyImageAsync(clipboard))
            {
                if (doc.BaseDirectory is not { Length: > 0 } folder)
                {
                    Status(Strings.StatusSaveBeforePastingImage);
                    return;
                }
                if (await PastedImage.SaveAsync(clipboard, folder, before, doc.IsMarkdown, Status) is not { } target) return;
                pasted = PastedImage.Reference(target, doc.IsMarkdown, ownLine: true);
                Status(string.Format(Strings.StatusImagePasted, target));
            }
            else
            {
                if (!textOnly && !doc.IsMarkdown) formatted = await PastedFormats.ReadAsync(clipboard);
                pasted = formatted?.Text ?? (await clipboard.TryGetTextAsync())?.Trim();
            }
            // Changed meanwhile, or another tab: the place found before no longer holds.
            if (string.IsNullOrEmpty(pasted) || doc != _doc || doc.SourceText != before) return;
            _current++;
            _refocusCurrent = true;
            doc.SourceText = BlockInsertion.InsertAfter(before, end, pasted);
            if (formatted is not null) Status(PastedFormats.Status(formatted));
        }
        catch (Exception ex)
        {
            Status(string.Format(Strings.StatusImagePasteFailed, ex.Message)); // a clipboard that failed: never the app
        }
    }

    /// <summary>Ctrl+C, Ctrl+X: the source of the selected blocks, or the one the keyboard is on, to the clipboard.</summary>
    private bool CopyBlocks(int i, bool cut)
    {
        var (first, last) = BlocksAt(i);
        if (_doc is null || Blocks(first, last) is not { } range || TopLevel.GetTopLevel(this)?.Clipboard is null) return false;
        var source = _doc.SourceText.Substring(range.Start, range.Length);
        var (markdown, folder) = (_doc.IsMarkdown, Path.GetDirectoryName(_doc.FilePath));
        SetClipboard(source, () => ClipboardHtml.Fragment(source, markdown, folder)); // the blocks' source, and their HTML
        return !cut || DeleteBlock(i);
    }

    private bool NewParagraphAfter(int i)
    {
        i = LastWith(i);
        if (WholeBlock(i) is not { } a) return false;
        OpenNewParagraph(InsertionPoint(_blockMap[i].Block, a.Start + a.Length));
        return true;
    }

    private void ShowBlockContextMenu(Control blockVis, BlockLayout block, Visual? clickTarget, Point pointInScroll, bool fromKeyboard = false)
    {
        if (_doc is null || !PanelIsCurrent()) return;

        var slice = SliceOf(block);
        if (slice is null)
        {
            if (_mainVm is not null)
                _mainVm.StatusText = Strings.StatusBlockFromIncludeCannotModify;
            return;
        }
        var (start, length) = slice.Value;

        var gesture = fromKeyboard ? Strings.GestureEnter : Strings.GestureClick;

        var items = new List<Control>();

        if (block is TableLayout table)
        {
            var cellItem = new MenuItem { Header = string.Format(Strings.MenuEditCellContent, gesture) };
            cellItem.Click += (_, _) => EnterCellEdit(blockVis, table, clickTarget, pointInScroll);
            items.Add(cellItem);

            var tableItem = new MenuItem { Header = Strings.MenuEditTableSource };
            tableItem.Click += (_, _) => EnterBlockEdit(blockVis, block);
            items.Add(tableItem);

            // Row/column/merge structure tools — span-aware via the table grid.
            // Guarded: a resolution/menu-build failure must never crash the
            // right-click; it just drops the structural tools and is logged.
            // Markdown tables get rows and columns through the source text.
            try
            {
                if (_doc.IsMarkdown && TryResolveCell(blockVis, table, clickTarget, pointInScroll, out _, out var mr, out var mc)
                    && mr < table.Rows.Count && mc < table.Rows[mr].Cells.Count
                    && CellSlice(table, mr, mc) is (int cellStart, _))
                {
                    items.Add(new Separator());
                    items.Add(new MenuItem { Header = Strings.MenuRow, ItemsSource = new List<Control>
                    {
                        Cmd(Strings.MenuInsertAbove, () => TableEditAt(cellStart, TableOp.RowAbove)),
                        Cmd(Strings.MenuInsertBelow, () => TableEditAt(cellStart, TableOp.RowBelow)),
                        Cmd(Strings.MenuDeleteRow, () => TableEditAt(cellStart, TableOp.DeleteRow)),
                    }.Concat(RowMoves(cellStart)).ToList() });
                    items.Add(new MenuItem { Header = Strings.MenuColumn, ItemsSource = new List<Control>
                    {
                        Cmd(Strings.MenuInsertLeft, () => TableEditAt(cellStart, TableOp.ColumnLeft)),
                        Cmd(Strings.MenuInsertRight, () => TableEditAt(cellStart, TableOp.ColumnRight)),
                        Cmd(Strings.MenuDeleteColumn, () => TableEditAt(cellStart, TableOp.DeleteColumn)),
                    }.Concat(ColumnMoves(cellStart)).ToList() });
                }
                else if (!_doc.IsMarkdown && TryResolveCell(blockVis, table, clickTarget, pointInScroll, out _, out var r, out var c)
                    && r < table.Rows.Count && c < table.Rows[r].Cells.Count)
                {
                    items.Add(new Separator());

                    // Moving and sorting go by the cell's place in the source, as in Markdown.
                    var at = CellSlice(table, r, c)?.Start;
                    var rowMenu = new MenuItem { Header = Strings.MenuRow };
                    rowMenu.ItemsSource = new List<Control>
                    {
                        Cmd(Strings.MenuInsertAbove, () => GridTableOp(table, g => g.InsertRow(r, below: false, table.HasHeader), 0, Strings.StatusRowInserted)),
                        Cmd(Strings.MenuInsertBelow, () => GridTableOp(table, g => g.InsertRow(r, below: true), 0, Strings.StatusRowInserted)),
                        Cmd(Strings.MenuDeleteRow, () => GridTableOp(table, g => g.DeleteRow(r), 0, Strings.StatusRowDeleted)),
                    }.Concat(at is int a1 ? RowMoves(a1) : []).ToList();
                    items.Add(rowMenu);

                    var colMenu = new MenuItem { Header = Strings.MenuColumn };
                    colMenu.ItemsSource = new List<Control>
                    {
                        Cmd(Strings.MenuInsertLeft, () => GridTableOp(table, g => g.InsertColumn(r, c, right: false), +1, Strings.StatusColumnInserted)),
                        Cmd(Strings.MenuInsertRight, () => GridTableOp(table, g => g.InsertColumn(r, c, right: true), +1, Strings.StatusColumnInserted)),
                        Cmd(Strings.MenuDeleteColumn, () => GridTableOp(table, g => g.DeleteColumn(r, c), -1, Strings.StatusColumnDeleted)),
                    }.Concat(at is int a2 ? ColumnMoves(a2) : []).ToList();
                    items.Add(colMenu);

                    var mergeItems = new List<Control>();
                    if (c + 1 < table.Rows[r].Cells.Count)
                        mergeItems.Add(Cmd(Strings.MenuMergeRight, () => GridTableOp(table, g => g.MergeRight(r, c), 0, Strings.StatusCellsMerged)));
                    if (r + 1 < table.Rows.Count)
                        mergeItems.Add(Cmd(Strings.MenuMergeDown, () => GridTableOp(table, g => g.MergeDown(r, c), 0, Strings.StatusCellsMerged)));
                    var clicked = table.Rows[r].Cells[c];
                    if (clicked.ColSpan > 1 || clicked.RowSpan > 1)
                        mergeItems.Add(Cmd(Strings.MenuSplitCell, () => GridTableOp(table, g => g.Split(r, c), 0, Strings.StatusCellSplit)));
                    if (mergeItems.Count > 0)
                    {
                        var mergeMenu = new MenuItem { Header = Strings.MenuMerge };
                        mergeMenu.ItemsSource = mergeItems;
                        items.Add(mergeMenu);
                    }
                }
            }
            catch (Exception ex)
            {
                _mainVm?.LogError("Table menu build failed", ex);
            }
        }
        else
        {
            var editItem = new MenuItem { Header = block is ImageLayout ? Strings.MenuEditSource : string.Format(Strings.MenuEditBlock, gesture) };
            editItem.Click += (_, _) => EnterBlockEdit(blockVis, block, NearestText(blockVis, block, pointInScroll));
            items.Add(editItem);
            // Its delimiters, its credit and the like are on no text of the page.
            if (block is ListLayout or QuoteLayout or AdmonitionLayout or ExampleLayout or SidebarLayout)
                items.Add(Cmd(Strings.MenuEditSource, () => EnterBlockEdit(blockVis, block, asSource: true)));
            if (block is ImageLayout) items.AddRange(PictureItems(Index));
            items.AddRange(FoldItems(Index));
            if (CanTurn(block))
                items.Add(new MenuItem { Header = Strings.MenuTurnInto, InputGesture = CommandKey.OnPlatform(new KeyGesture(Key.Oem2, KeyModifiers.Control)), ItemsSource = TurnIntoItems(Index) });
        }

        items.Add(new Separator());

        // Found again on click: a render meanwhile may have moved the block.
        int Index() => _blockMap.FindIndex(b => b.Vis == blockVis);
        // With the keys the page takes for them, as the menu bar shows its own.
        items.Add(Cmd(Strings.MenuCut, () => CopyBlocks(Index(), cut: true), ApplicationCommands.Cut.Gesture));
        items.Add(Cmd(Strings.MenuCopy, () => CopyBlocks(Index(), cut: false), ApplicationCommands.Copy.Gesture));
        items.Add(Cmd(Strings.MenuPaste, () => PasteBlocks(Index()), ApplicationCommands.Paste.Gesture));
        items.Add(new Separator());
        var (first, _) = BlocksAt(Index());
        var moveUp = Cmd(Strings.MenuMoveUp, () => MovePast(Index(), -1), CommandKey.OnPlatform(new KeyGesture(Key.Up, KeyModifiers.Control | KeyModifiers.Shift)));
        var moveDown = Cmd(Strings.MenuMoveDown, () => MovePast(Index(), 1), CommandKey.OnPlatform(new KeyGesture(Key.Down, KeyModifiers.Control | KeyModifiers.Shift)));
        var duplicate = Cmd(Strings.MenuDuplicateBlock, () => DuplicateBlock(Index()), CommandKey.OnPlatform(new KeyGesture(Key.D, KeyModifiers.Control | KeyModifiers.Alt)));
        moveUp.IsEnabled = !StaysOnTop(Math.Max(0, first - 1));
        moveDown.IsEnabled = duplicate.IsEnabled = !StaysOnTop(first);
        items.AddRange([moveUp, moveDown, duplicate]);
        items.Add(Cmd(Strings.MenuDeleteBlock, () => DeleteBlock(Index()), new KeyGesture(Key.Delete)));
        items.Add(Cmd(Strings.MenuNewParagraph, () => NewParagraphAfter(Index()), CommandKey.OnPlatform(new KeyGesture(Key.N, KeyModifiers.Control | KeyModifiers.Shift))));

        items.Add(new Separator());
        var markdown = _doc.IsMarkdown;
        var top = WholeBlock(Index())?.Start ?? start; // above its title and attribute lines too
        var end = LastWith(Index());
        var below = WholeBlock(end) is { } to ? InsertionPoint(_blockMap[end].Block, to.Start + to.Length) : InsertionPoint(block, start + length);
        if (block is not (FrontMatterLayout or TitleLayout))
            items.Add(BuildInsertSubmenu(Strings.MenuInsertAbove, markdown,
                snippet => { if (_doc is not null) _doc.SourceText = BlockInsertion.InsertBefore(_doc.SourceText, top, snippet); }));
        items.Add(BuildInsertSubmenu(Strings.MenuInsertBelow, markdown,
            snippet => { if (_doc is not null) _doc.SourceText = BlockInsertion.InsertAfter(_doc.SourceText, below, snippet); }));

        var menu = new ContextMenu { ItemsSource = items };
        if (fromKeyboard) OpenAtBlock(menu, clickTarget as Control ?? blockVis);
        else menu.Open(blockVis);
    }

    /// <summary>A menu opened from the keyboard: just below the block's first line, not at the pointer.</summary>
    private static void OpenAtBlock(ContextMenu menu, Control vis)
    {
        menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        menu.PlacementRect = new Rect(0, 0, 1, Math.Min(vis.Bounds.Height, 24));
        menu.Open(vis);
    }

    /// <summary>
    /// Context menu for a right-click that didn't land on a block — a gap
    /// between blocks, the margin, or an empty document. Inserts the chosen
    /// block AT THE CLICK LOCATION (after the nearest block above the click,
    /// or before the first block when the click is above everything, or as
    /// the document's only block when empty) so the new content appears where
    /// the user clicked rather than scrolling off the end.
    /// </summary>
    private void ShowInsertMenuAt(Point pointInScroll)
    {
        if (_doc is null || !PanelIsCurrent()) return;
        new ContextMenu { ItemsSource = BuildInsertLeaves(InsertAt(pointInScroll), _doc.IsMarkdown) }.Open(this);
    }

    /// <summary>Puts new blocks after the nearest block above <paramref name="pointInScroll"/>.</summary>
    private Action<string> InsertAt(Point pointInScroll)
    {
        var contentY = pointInScroll.Y + PreviewScroll.Offset.Y;

        BlockLayout? above = null;
        double aboveTop = double.NegativeInfinity;
        BlockLayout? first = null;
        double firstTop = double.PositiveInfinity;

        foreach (var (vis, block) in _blockMap)
        {
            if (vis.TranslatePoint(default, PreviewScroll) is not Point tp) continue;
            var top = tp.Y + PreviewScroll.Offset.Y;
            if (top < firstTop) { firstTop = top; first = block; }
            if (top <= contentY && top > aboveTop) { aboveTop = top; above = block; }
        }

        if (first is FrontMatterLayout or TitleLayout) above ??= first; // nothing goes above it

        // Pick the splice action by location, preferring "after the block
        // above the click". Falls back through "before the first block" to
        // "append" so an include-only or empty region still works.
        Action<string> insert = snippet =>
        {
            if (_doc is null) return;
            _doc.SourceText = BlockInsertion.Append(_doc.SourceText, snippet);
        };

        if (above is not null
            && SliceOf(above) is (int s, int len))
        {
            var end = InsertionPoint(above, s + len);
            insert = snippet =>
            {
                if (_doc is not null)
                    _doc.SourceText = BlockInsertion.InsertAfter(_doc.SourceText, end, snippet);
            };
        }
        else if (first is not null
            && SliceOf(first) is (int fs, _))
        {
            insert = snippet =>
            {
                if (_doc is not null)
                    _doc.SourceText = BlockInsertion.InsertBefore(_doc.SourceText, fs, snippet);
            };
        }

        return insert;
    }

    /// <summary>The image <paramref name="files"/> as blocks, saved beside the document; null when there is none,
    /// or when the document changed meanwhile.</summary>
    private async Task<string?> ImageBlocks(IReadOnlyList<string> files)
    {
        if (_doc is not { } doc) return null;
        var before = doc.SourceText;
        var blocks = await PastedImage.ReferencesAsync(files, doc.BaseDirectory, before, doc.IsMarkdown, ownLine: true,
            text => { if (_mainVm is not null) _mainVm.StatusText = text; });
        return doc == _doc && doc.SourceText == before ? blocks : null;
    }

    private async void PickImages(Action<string> insert, bool several = true)
    {
        if (TopLevel.GetTopLevel(this) is not { } window || _doc is not { } doc) return;
        var before = doc.SourceText;
        var files = await PastedImage.PickAsync(window, several);
        if (doc == _doc && doc.SourceText == before && await ImageBlocks(files) is { } blocks) insert(blocks);
    }

    /// <summary>Image files dropped on the page: blocks after the one above the pointer.</summary>
    public async Task DropImages(IReadOnlyList<string> files, DragEventArgs e)
    {
        if (Reading || _mainVm?.PagePreview == true) return;
        var (doc, at) = (_doc, e.GetPosition(PreviewScroll));
        CommitBlockEdit();
        if (await ImageBlocks(files) is not { } blocks) return;
        // What was typed in the text just closed has to be on the page first: places are found there.
        for (var wait = 0; wait < 40 && _doc?.SourceText != _panelSource; wait++) await Task.Delay(50);
        if (doc == _doc && PanelIsCurrent()) InsertAt(at)(blocks); // else another tab's by now
    }

    /// <summary>A menu item that runs <paramref name="action"/> on click.</summary>
    // A table's rows and columns rearranged, and its columns aligned, from the cell at source offset `at`.
    private List<Control> RowMoves(int at) =>
    [
        new Separator(),
        Cmd(Strings.MenuMoveUp, () => TableEditAt(at, TableOp.MoveRowUp)),
        Cmd(Strings.MenuMoveDown, () => TableEditAt(at, TableOp.MoveRowDown)),
    ];

    private List<Control> ColumnMoves(int at) =>
    [
        new Separator(),
        Cmd(Strings.TableAlignLeft, () => TableEditAt(at, TableOp.AlignLeft)),
        Cmd(Strings.TableAlignCenter, () => TableEditAt(at, TableOp.AlignCenter)),
        Cmd(Strings.TableAlignRight, () => TableEditAt(at, TableOp.AlignRight)),
        new Separator(),
        Cmd(Strings.MenuMoveLeft, () => TableEditAt(at, TableOp.MoveColumnLeft)),
        Cmd(Strings.MenuMoveRight, () => TableEditAt(at, TableOp.MoveColumnRight)),
        new Separator(),
        Cmd(Strings.MenuSortAscending, () => TableEditAt(at, TableOp.SortAscending)),
        Cmd(Strings.MenuSortDescending, () => TableEditAt(at, TableOp.SortDescending)),
    ];

    private static MenuItem Cmd(string header, Action action, KeyGesture? key = null)
    {
        var item = new MenuItem { Header = header, InputGesture = key };
        item.Click += (_, _) => action();
        return item;
    }

    /// <summary>An "Insert …" submenu whose leaves splice a block snippet via
    /// <paramref name="insert"/>.</summary>
    private MenuItem BuildInsertSubmenu(string header, bool markdown, Action<string> insert) =>
        new() { Header = header, ItemsSource = BuildInsertLeaves(insert, markdown) };

    /// <summary>The shared list of block-type leaf items.</summary>
    private List<Control> BuildInsertLeaves(Action<string> insert, bool markdown)
    {
        MenuItem Leaf(string label, string snippet)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => insert(snippet);
            return item;
        }

        if (markdown)
            return
            [
                Leaf(Strings.InsertParagraph, BlockSnippets.Paragraph),
                Leaf(Strings.InsertHeadingH2, MarkdownBlockSnippets.Heading(1)),
                Leaf(Strings.InsertHeadingH3, MarkdownBlockSnippets.Heading(2)),
                Leaf(Strings.InsertBulletedList, MarkdownBlockSnippets.BulletList),
                Leaf(Strings.InsertNumberedList, MarkdownBlockSnippets.NumberedList),
                new Separator(),
                Cmd(Strings.InsertImageFile, () => PickImages(insert)),
                Leaf(Strings.InsertTable, MarkdownBlockSnippets.Table),
                Leaf(Strings.InsertCodeBlock, MarkdownBlockSnippets.CodeBlock),
                Leaf(Strings.InsertNote, MarkdownBlockSnippets.Note),
                Leaf(Strings.InsertHorizontalRule, MarkdownBlockSnippets.ThematicBreak),
            ];
        return
        [
            Leaf(Strings.InsertParagraph, BlockSnippets.Paragraph),
            Leaf(Strings.InsertHeadingH2, BlockSnippets.Heading(1)),
            Leaf(Strings.InsertHeadingH3, BlockSnippets.Heading(2)),
            Leaf(Strings.InsertBulletedList, BlockSnippets.BulletList),
            Leaf(Strings.InsertNumberedList, BlockSnippets.NumberedList),
            new Separator(),
            Cmd(Strings.InsertImageFile, () => PickImages(insert)),
            Leaf(Strings.InsertTable, BlockSnippets.Table),
            Leaf(Strings.InsertCodeBlock, BlockSnippets.CodeBlock),
            Leaf(Strings.InsertNote, BlockSnippets.Note),
            Leaf(Strings.InsertHorizontalRule, BlockSnippets.ThematicBreak),
        ];
    }

    // ── Table structure: resolve the clicked cell + row/column ops ───────

    /// <summary>
    /// Resolve the clicked table cell to its (rowIndex, cellIndex) and the
    /// grid child that renders it. By visual ancestry when the click landed on
    /// cell content; geometrically otherwise (the transparent part of a cell
    /// isn't hit-test visible). The cell index is into the row's <em>declared</em>
    /// cells, matching the renderer's row-major child order.
    /// </summary>
    private bool TryResolveCell(Control tableVis, TableLayout table, Visual? clickTarget,
        Point pointInScroll, out Control cellControl, out int rowIndex, out int cellIndex)
    {
        cellControl = null!;
        rowIndex = -1;
        cellIndex = -1;

        var grid = tableVis as Grid ?? FindDescendantGrid(tableVis);
        if (grid is null) return false;

        var cc = FindGridDirectChild(grid, clickTarget);
        if (cc is null && PreviewScroll.TranslatePoint(pointInScroll, grid) is Point gp)
            cc = grid.Children.OfType<Control>().FirstOrDefault(c => c.Bounds.Contains(gp));
        if (cc is null) return false;

        var flat = grid.Children.IndexOf(cc);
        if (flat < 0) return false;

        var r = 0;
        var idx = flat;
        while (r < table.Rows.Count && idx >= table.Rows[r].Cells.Count)
        {
            idx -= table.Rows[r].Cells.Count;
            r++;
        }
        if (r >= table.Rows.Count) return false;

        cellControl = cc;
        rowIndex = r;
        cellIndex = idx;
        return true;
    }

    /// <summary>Mutate the document's source as a list of physical lines.</summary>
    private void EditSourceLines(Action<List<string>> mutate)
    {
        if (_doc is null) return;
        var lines = _doc.SourceText.Split('\n').ToList();
        mutate(lines);
        _doc.SourceText = string.Join("\n", lines);
    }

    /// <summary>
    /// Apply a structural edit to a table through the span-aware
    /// <see cref="TableGrid"/>: locate the table's body lines, parse them, run
    /// <paramref name="op"/>, and splice the re-serialised body back, adjusting
    /// the <c>cols=</c> attribute by <paramref name="colDelta"/>. Falls back with
    /// a status message when the table can't be modelled (multi-line cells,
    /// multiplier specs), and is a silent no-op when the op doesn't apply (e.g.
    /// no neighbour to merge).
    /// </summary>
    private void GridTableOp(TableLayout table, Func<TableGrid, bool> op, int colDelta, string okStatus)
    {
        if (!PanelIsCurrent()) return;
        var startLine = IncludeExpansionMap.AstLineToEditor(_astToEditor, table.Source.Start.Line - 1, fallback: -1);
        var endLine = IncludeExpansionMap.AstLineToEditor(_astToEditor, table.Source.End.Line - 1, fallback: -1);
        if (startLine < 0 || endLine < startLine)
        {
            if (_mainVm is not null) _mainVm.StatusText = Strings.StatusTableNotEditable;
            return;
        }

        var colsLine = FindColsLine(table);
        string? status = null;
        try
        {
            EditSourceLines(lines =>
            {
                if (endLine >= lines.Count) return;

                int open = -1, close = -1;
                for (var i = startLine; i <= endLine && i < lines.Count; i++)
                    if (AsciiDocContextAnalyzer.IsTableFence(lines[i].Trim()))
                    {
                        if (open < 0) open = i;
                        close = i;
                    }
                if (open < 0 || close <= open) return;

                var body = lines.GetRange(open + 1, close - open - 1);
                // The renderer's row 0 knows the real width (cols= included).
                int? width = table.Rows.Count > 0 ? table.Rows[0].Cells.Sum(c => c.ColSpan) : null;
                var grid = TableGrid.Parse(body, width);
                if (grid is null)
                {
                    // A row short of cells (the parser warns of it) or a valid layout the row model can't hold.
                    status = _doc!.Diagnostics.Any(d => d.Hint is not null && d.Line >= open && d.Line <= close)
                        ? Strings.StatusTableCellsDontFill
                        : Strings.StatusEditTableSourceForLayout;
                    return;
                }
                if (!op(grid)) return;

                var newBody = grid.ToLines().Select(line => lines[open].EndsWith('\r') ? line + "\r" : line).ToList();
                lines.RemoveRange(open + 1, close - open - 1);
                lines.InsertRange(open + 1, newBody);

                if (colDelta != 0 && colsLine is int cl && cl < lines.Count
                    && TableStructure.AdjustColsAttribute(lines[cl], grid.EditedColumn, colDelta) is string adj)
                    lines[cl] = adj;

                status = okStatus;
            });
        }
        catch (Exception ex)
        {
            _mainVm?.LogError("Table edit failed", ex);
            status = string.Format(Strings.StatusTableEditFailed, ex.GetType().Name);
        }

        if (status is not null && _mainVm is not null) _mainVm.StatusText = status;
    }

    /// <summary>Editor line of the table's <c>[cols=…]</c> attribute, scanning
    /// the few block-attribute/title lines just above the <c>|===</c> opener,
    /// or null when the table has no cols spec.</summary>
    private int? FindColsLine(TableLayout table)
    {
        if (_doc is null) return null;
        var tableStart = IncludeExpansionMap.AstLineToEditor(_astToEditor, table.Source.Start.Line - 1, fallback: -1);
        if (tableStart < 0) return null;

        var lines = _doc.SourceText.Split('\n');
        for (var i = tableStart - 1; i >= 0 && i >= tableStart - 3; i--)
        {
            var ln = lines[i].Trim();
            if (TableStructure.DeclaresCols(ln)) return i;
            if (ln.Length == 0) break;                       // blank line → previous block
            if (!ln.StartsWith('[') && !ln.StartsWith('.')) break; // not an attribute/title
        }
        return null;
    }

    /// <summary>Direct child of <paramref name="grid"/> on the visual
    /// ancestry path of <paramref name="node"/>, or null.</summary>
    private static Control? FindGridDirectChild(Grid grid, Visual? node)
    {
        var cur = node;
        while (cur is not null)
        {
            var parent = cur.GetVisualParent();
            if (ReferenceEquals(parent, grid) && cur is Control c) return c;
            cur = parent;
        }
        return null;
    }

    /// <summary>True when the visual sits inside a ScrollBar (so the press
    /// is a scroll interaction, not a content click).</summary>
    private static bool IsInScrollBar(Visual? node)
    {
        var cur = node;
        while (cur is not null)
        {
            if (cur is ScrollBar) return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    private sealed class BlockEditState
    {
        public required TextEditor Editor { get; init; }
        public required Control Host { get; init; }
        /// <summary>The text shown as on the page; null in a box of source.</summary>
        public required LiveText? Text { get; init; }
        /// <summary>Text one types in as on the page, written to the document at each pause; else a box of source, applied or cancelled.</summary>
        public bool Live => Text is not null;
        /// <summary>Puts the block back on the page, its text not changed since the page was drawn.</summary>
        public required Action Restore { get; set; }
        /// <summary>Where the edited stretch of the document starts, and what the document holds there.</summary>
        public required int Start { get; set; }
        public required string Slice { get; set; }
        public int Length => Slice.Length;
        /// <summary>The document's text, what is typed and not written left out.</summary>
        public required string Source { get; set; }
        /// <summary>The open table cell, by row and declared cell; null for a whole block.</summary>
        public (int Row, int Cell)? Cell { get; init; }
        /// <summary>The text of the block that is open, as it was when it opened, its place among them and their number;
        /// null for a cell and for a block open whole.</summary>
        public PageText? Page { get; init; }
        public int Number { get; init; }
        public int Count { get; init; }
        /// <summary>Text to format, not code or a table's source.</summary>
        public bool Prose { get; init; }
        /// <summary>For a new paragraph nothing was typed in yet: the document's text before it went in.</summary>
        public string? NewParagraph { get; set; }

        /// <summary>Authoring-assist controller for the inline editor, so the
        /// WYSIWYG block editor gets the same completion/snippets/smart-typing
        /// as the source pane.</summary>
        public CompletionController? Assist { get; set; }
    }

    /// <summary>Walk up from <paramref name="from"/> to the nearest
    /// <see cref="TextBlock"/> ancestor (inclusive), or null.</summary>
    private static TextBlock? FindAncestorTextBlock(Visual? from)
    {
        var cur = from;
        while (cur is not null)
        {
            if (cur is TextBlock tb) return tb;
            cur = cur.GetVisualParent();
        }
        return null;
    }

    /// <summary>
    /// Depth-first walk of an inline collection accumulating each
    /// <see cref="Run"/>'s character length to locate the inline whose text
    /// range contains <paramref name="target"/>, returning the most-specific
    /// non-None <see cref="AvaloniaRenderer.SourceRangeProperty"/> on the path
    /// to it (leaf Run's range, else nearest ancestor Span's). Ranges are
    /// absolute since AdocNet 1.0.10.
    /// </summary>
    internal static bool TryFindInlineRange(
        IEnumerable<Inline> inlines, ref int pos, int target, SourceRange inherited, out SourceRange result)
    {
        foreach (var inline in inlines)
        {
            var here = AvaloniaRenderer.GetSourceRange(inline);
            var effective = here.IsNone ? inherited : here;

            switch (inline)
            {
                case Run run:
                    var len = run.Text?.Length ?? 0;
                    if (target >= pos && target < pos + len)
                    {
                        result = effective;
                        return true;
                    }
                    pos += len;
                    break;

                case Span span:
                    if (TryFindInlineRange(span.Inlines, ref pos, target, effective, out result))
                        return true;
                    break;

                // The text layout counts these too: a line break as a newline
                // (two characters on Windows), an embedded control (the
                // checklist box) as one.
                case LineBreak:
                    pos += Environment.NewLine.Length;
                    break;

                case InlineUIContainer:
                    pos += 1;
                    break;
            }
        }
        result = SourceRange.None;
        return false;
    }

    /// <summary>True if <paramref name="node"/> is <paramref name="ancestor"/>
    /// or a visual descendant of it.</summary>
    private static bool IsAncestorOrSelf(Visual ancestor, Visual? node)
    {
        var cur = node;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor)) return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    /// <summary>
    /// Walk up from <paramref name="node"/> to the direct child of
    /// <paramref name="grid"/> on its ancestry path and return that child's
    /// <c>Grid.Row</c>, or -1 if the node isn't inside the grid.
    /// </summary>
    private static int FindGridRowOf(Grid grid, Visual? node)
    {
        var cur = node;
        while (cur is not null)
        {
            var parent = cur.GetVisualParent();
            if (ReferenceEquals(parent, grid) && cur is Control c)
                return Grid.GetRow(c);
            cur = parent;
        }
        return -1;
    }

    /// <summary>
    /// Tells the preview to scroll so that the given source line is at the
    /// top. When a (line → Y) marker map is available from the last render,
    /// uses linear interpolation between markers; otherwise falls back to a
    /// ratio-based mapping over total source lines. Clamped to the preview's
    /// scroll range, then pulled <paramref name="toEnd"/> of the way to its end
    /// (see <see cref="ScrollSyncCalculator.EaseToEnd"/>).
    /// </summary>
    public void SyncToSourceLine(int sourceLine, double fraction, int totalSourceLines, double toEnd = 0)
    {
        _lastSyncLine = sourceLine;
        _lastSyncFrac = fraction;
        _lastSyncTotal = totalSourceLines;
        _lastSyncToEnd = toEnd;

        if (totalSourceLines <= 1) return;

        var max = Math.Max(0, PreviewScroll.Extent.Height - PreviewScroll.Viewport.Height);
        var y = ScrollSyncCalculator.ComputePreviewOffset(
            sourceLine, fraction, _lineMap, PreviewScroll.Extent.Height, PreviewScroll.Viewport.Height,
            totalSourceLines);
        PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, y + (max - y) * toEnd);
    }

    /// <summary>
    /// Scrolls so the given 0-based source line is at the top, or in the
    /// <paramref name="middle"/>, without touching the Split sync state (a
    /// later re-render must not snap back). Its block becomes the one the
    /// keyboard goes to. Without a line map (Page Preview) the position is proportional.
    /// </summary>
    public void ScrollToSourceLine(int sourceLine, int totalSourceLines, bool middle = false)
    {
        // The block that holds the line: the last that starts before it could be one drawn at the page's end, as the footnotes.
        var block = ProblemBlock(sourceLine) is >= 0 and var holder ? holder : BlockAtLine(sourceLine);
        Reveal(block);
        if (block >= 0 && block < _blockMap.Count) _current = block;
        if (!middle || _lineMap is not { Count: > 0 })
        {
            ScrollToLine(sourceLine, totalSourceLines);
            return;
        }
        var viewport = PreviewScroll.Viewport.Height;
        var y = ScrollSyncCalculator.ComputePreviewOffset(sourceLine, 0, _lineMap, double.MaxValue, viewport, totalSourceLines);
        PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X,
            Math.Clamp(y - viewport * 0.4, 0, Math.Max(0, PreviewScroll.Extent.Height - viewport)));
    }

    private void ScrollToLine(int sourceLine, int totalSourceLines) =>
        PreviewScroll.Offset = new Vector(PreviewScroll.Offset.X, ScrollSyncCalculator.ComputePreviewOffset(
            sourceLine, 0, _lineMap, PreviewScroll.Extent.Height, PreviewScroll.Viewport.Height, totalSourceLines));

    /// <summary>
    /// Walk the visual subtree and return the maximum Y-coordinate of any
    /// painted descendant, in <paramref name="root"/>'s coordinate space.
    /// Uses TranslatePoint per descendant to get correct nested coords.
    /// </summary>
    private static double FindDeepestBottom(Control root)
    {
        double max = root.Bounds.Height;
        var stack = new Stack<Visual>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var v = stack.Pop();
            if (v is Control c)
            {
                var bl = c.TranslatePoint(new Point(0, c.Bounds.Height), root);
                if (!c.IsVisible) continue; // in a folded section
                if (bl is not null && bl.Value.Y > max) max = bl.Value.Y;
            }
            foreach (var child in v.GetVisualChildren())
                stack.Push(child);
        }
        return max;
    }

    private static void InvalidateMeasureAll(Control root)
    {
        var stack = new Stack<Visual>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var v = stack.Pop();
            if (v is Layoutable layoutable)
                layoutable.InvalidateMeasure();
            foreach (var c in v.GetVisualChildren())
                stack.Push(c);
        }
    }

    /// <summary>
    /// Build the (editorLine → contentY) map from the authoritative
    /// block-to-visual map. Each block's <see cref="BlockLayout.Source"/> is
    /// the absolute document range, and the visual was rendered 1:1 for that
    /// block, so there's no positional drift. For tables we additionally drill
    /// into the rendered Grid and emit one marker per row using
    /// <see cref="TableRowLayout.Source"/> (also absolute), giving row-level
    /// precision. AST lines are post-include-expansion, translated to editor
    /// lines via <see cref="IncludeExpansionMap"/>; anything from an included
    /// file (editorLine &lt; 0) is skipped.
    /// </summary>
    private SortedList<int, double>? BuildLineMap()
    {
        // AST→editor line map projected from the render's authoritative line
        // origins (AdocNet 1.0.13, #46) — same parse that produced _blockMap.
        var astToEditor = IncludeExpansionMap.FromLineOrigins(_doc?.LineOrigins);
        _astToEditor = astToEditor;

        var map = new SortedList<int, double>();

        foreach (var (vis, block) in _blockMap.Where(b => b.Vis.IsVisible))
        {
            AddAbsMarker(map, block.Source, vis, astToEditor);

            if (block is TableLayout table)
                AddTableRowMarkers(map, vis, table, astToEditor);
        }

        return map.Count > 0 ? map : null;
    }

    /// <summary>A control's Y in the scrolled content. Measured from the content itself, not
    /// the viewport plus the offset: a map built just after the offset changed, before the
    /// content was arranged for it, would be off by that change.</summary>
    private double? ContentY(Visual vis) => vis.TranslatePoint(default, PreviewHost)?.Y + PreviewHost.Margin.Top;

    /// <summary>Record (editorLine → control's content-space Y) for an
    /// absolute source range, keeping the topmost Y per line.</summary>
    private void AddAbsMarker(SortedList<int, double> map, SourceRange src, Control vis, int[] astToEditor)
    {
        if (src.IsNone) return;
        var editorLine = IncludeExpansionMap.AstLineToEditor(astToEditor, src.Start.Line - 1, fallback: -1);
        if (editorLine < 0) return;
        if (ContentY(vis) is not { } y) return;
        if (!map.TryGetValue(editorLine, out var existing)) map.Add(editorLine, y);
        else if (y < existing) map[editorLine] = y;
    }

    /// <summary>
    /// Drill into a table's rendered Grid and emit one (editorLine → rowY)
    /// marker per row, pairing Grid rows (by attached Grid.Row) with the
    /// TableLayout's rows in order. Each <see cref="TableRowLayout.Source"/>
    /// is absolute.
    /// </summary>
    private void AddTableRowMarkers(SortedList<int, double> map, Control tableVis, TableLayout table, int[] astToEditor)
    {
        var grid = tableVis as Grid ?? FindDescendantGrid(tableVis);
        if (grid is null) return;

        // Min Y per Grid row index.
        var rowY = new Dictionary<int, double>();
        foreach (var child in grid.Children.OfType<Control>())
        {
            var r = Grid.GetRow(child);
            if (r < 0) continue;
            if (ContentY(child) is not { } y) continue;
            if (!rowY.TryGetValue(r, out var ey) || y < ey) rowY[r] = y;
        }

        for (int r = 0; r < table.Rows.Count; r++)
        {
            if (!rowY.TryGetValue(r, out var y)) continue;
            var src = table.Rows[r].Source;
            if (src.IsNone) continue;
            var editorLine = IncludeExpansionMap.AstLineToEditor(astToEditor, src.Start.Line - 1, fallback: -1);
            if (editorLine < 0) continue;
            if (!map.TryGetValue(editorLine, out var existing)) map.Add(editorLine, y);
            else if (y < existing) map[editorLine] = y;
        }
    }

    /// <summary>First <see cref="Grid"/> in the visual subtree, or null.</summary>
    private static Grid? FindDescendantGrid(Visual root)
    {
        var stack = new Stack<Visual>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var v = stack.Pop();
            if (v is Grid g) return g;
            foreach (var c in v.GetVisualChildren()) stack.Push(c);
        }
        return null;
    }
}
