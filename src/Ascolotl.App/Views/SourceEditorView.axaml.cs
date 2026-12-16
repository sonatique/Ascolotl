using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.Search;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;

namespace Ascolotl.App.Views;

public partial class SourceEditorView : UserControl
{
    private DocumentViewModel? _currentDocument;
    private bool _updatingFromEditor;
    private bool _restoringTopLine;
    private int _tooltipLine = -1;
    private readonly DiagnosticRenderer _diagnosticRenderer = new();
    private readonly CompletionController _assist;
    // Each tab's text with its own undo history, kept while the tab is open.
    private readonly ConditionalWeakTable<DocumentViewModel, TextDocument> _texts = new();

    public SourceEditorView()
    {
        InitializeComponent();
        SearchPanel.Install(Editor);
        Editor.Options.HighlightCurrentLine = true;
        Editor.Options.AllowScrollBelowDocument = false; // the last line stops at the bottom
        Editor.Options.LineHeightFactor = 1.35 / 1.32; // 1.35 times the font size, from JetBrains Mono's own 1.32
        Avalonia.Automation.AutomationProperties.SetName(Editor.TextArea, Ascolotl.Core.Resources.Strings.ModeSource);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_diagnosticRenderer);
        InitWriting();
        Editor.TextArea.TextView.PointerMoved += OnEditorPointerMoved;
        Editor.TextArea.TextView.ScrollOffsetChanged += OnEditorScrolled;

        // Authoring assist: completion, snippet tab-stops, smart typing, and the
        // status-bar syntax hint (pushed onto the active document).
        _assist = new CompletionController(Editor, hint =>
        {
            if (_currentDocument is not null)
                _currentDocument.SyntaxHint = hint ?? string.Empty;
        });

        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged += OnThemeChanged;

        DataContextChanged += OnDataContextChanged;
        Editor.TextChanged += OnEditorTextChanged;
        Editor.TextArea.Caret.PositionChanged += OnCaretPositionChanged;

        Editor.TextArea.TextView.LineTransformers.Add(_colorizer);

        // Colours for the current theme (light or dark)
        OnThemeChanged(null, EventArgs.Empty);
    }

    private MainWindowViewModel? MainVm => (TopLevel.GetTopLevel(this) as Window)?.DataContext as MainWindowViewModel;

    /// <summary>Focus mode and typewriter mode: see <see cref="PreviewView"/>, which has them on the page.</summary>
    private void InitWriting()
    {
        // In Split the page may be where one writes.
        Editor.TextArea.TextView.BackgroundRenderers.Add(new FocusRenderer(Editor, () =>
            MainVm is { FocusMode: true } vm && (vm.EditorMode == EditorMode.Source || Editor.TextArea.IsKeyboardFocusWithin)));
        Editor.TextArea.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsKeyboardFocusWithinProperty) return;
            ShowWriting();
            if (Editor.TextArea.IsKeyboardFocusWithin) TakeCursor();
        };
        Editor.TextArea.Caret.PositionChanged += (_, _) => ShowWriting();

        // Only what is typed, not a click or a tab shown again, brings the caret's line to the middle.
        var was = 0;
        Editor.AddHandler(KeyDownEvent, (_, _) => was = Editor.CaretOffset, RoutingStrategies.Tunnel, handledEventsToo: true);
        Editor.AddHandler(TextInputEvent, (_, _) => was = Editor.CaretOffset, RoutingStrategies.Tunnel, handledEventsToo: true);
        Editor.AddHandler(KeyDownEvent, (_, _) => CentreCaret(was), RoutingStrategies.Bubble, handledEventsToo: true);
        Editor.AddHandler(TextInputEvent, (_, _) => CentreCaret(was), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The caret moved, or a mode was turned on or off.</summary>
    public void ShowWriting()
    {
        Editor.Options.AllowScrollBelowDocument = MainVm?.TypewriterMode == true; // room for the last line to come up to the middle
        if (MainVm?.FocusMode == true || _veiled) Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Caret);
        _veiled = MainVm?.FocusMode == true;
    }

    private bool _veiled;

    private void CentreCaret(int was)
    {
        if (MainVm?.TypewriterMode != true || Editor.CaretOffset == was) return;
        Dispatcher.UIThread.Post(() =>
        {
            var view = Editor.TextArea.TextView;
            view.EnsureVisualLines();
            if (Editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                scroll.Offset = scroll.Offset.WithY(view.GetVisualPosition(Editor.TextArea.Caret.Position, VisualYPosition.LineMiddle).Y - scroll.Viewport.Height / 2);
        }, DispatcherPriority.Background);
    }

    private readonly AsciiDocColorizer _colorizer = new();

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        var isDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        static Avalonia.Media.SolidColorBrush Brush(string hex) => new(Avalonia.Media.Color.Parse(hex));

        Editor.LineNumbersForeground = Brush(isDark ? "#89847F" : "#77736E"); // 4.5:1, readable
        // The current line is a quiet band; the rose caret marks where you are.
        Editor.TextArea.TextView.CurrentLineBackground = Brush(isDark ? "#262321" : "#F4F2EE");
        Editor.TextArea.TextView.CurrentLineBorder = new Avalonia.Media.Pen(Avalonia.Media.Brushes.Transparent, 0);
        Editor.TextArea.Caret.CaretBrush = Brush(isDark ? "#E8608A" : "#D94F7A");
        Editor.TextArea.SelectionBrush = Brush(isDark ? "#4A2535" : "#F7DCE5");
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.SelectionBorder = null;

        _colorizer.UseTheme(isDark);
        _diagnosticRenderer.DarkTheme = isDark; // the warning squiggle's amber follows the page
        Editor.TextArea.TextView.Redraw();
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_currentDocument is not null)
        {
            _currentDocument.PropertyChanged -= OnDocumentPropertyChanged;
        }

        _currentDocument = DataContext as DocumentViewModel;

        if (_currentDocument is not null)
        {
            _currentDocument.PropertyChanged += OnDocumentPropertyChanged;
            _restoringTopLine = true; // the text swap scrolls to the top: not the user
            LoadTextFromDocument(_currentDocument);
            ApplyFormat(_currentDocument); // after the text: the syntax hint reads it
            Editor.FontSize = _currentDocument.FontSize;
            UpdateDiagnostics(_currentDocument);
            RestoreTopLine(_currentDocument);
        }
    }

    /// <summary>Shown again after the page: to where the page was.</summary>
    public void ShowTopLine()
    {
        if (_currentDocument is { } doc) RestoreTopLine(doc);
    }

    /// <summary>Back to where this tab was (in this session or the last one), once the text is laid out.</summary>
    private void RestoreTopLine(DocumentViewModel doc) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(doc, _currentDocument)) return;
            _restoringTopLine = false;
            var line = Math.Clamp(doc.TopLine + 1, 1, Editor.Document.LineCount);
            // The caret comes too: typing and the status-bar hint follow what you see.
            Editor.CaretOffset = Editor.Document.GetLineByNumber(line).Offset;
            if (MainVm?.InPlaceEditOpen != true) TakeCursor(); // else one goes on typing on the page
            if (Editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
                scroll.Offset = new Vector(scroll.Offset.X, Editor.TextArea.TextView.GetVisualTopByDocumentLine(line));
        }, DispatcherPriority.Loaded);

    // The tab's position, for switching back and the next session. WYSIWYG's
    // hidden editor doesn't speak for the view: the page does (PreviewView).
    private void OnEditorScrolled(object? sender, EventArgs e)
    {
        if (_restoringTopLine || _currentDocument is null || !Editor.IsEffectivelyVisible) return;
        var textView = Editor.TextArea.TextView;
        _currentDocument.TopLine = (textView.GetDocumentLineByVisualTop(textView.ScrollOffset.Y)?.LineNumber ?? 1) - 1;
    }

    private void ApplyFormat(DocumentViewModel doc)
    {
        _colorizer.Markdown = doc.IsMarkdown;
        _assist.Markdown = doc.IsMarkdown;
        _assist.DocumentFolder = () => doc.BaseDirectory;
        Editor.TextArea.TextView.Redraw();
    }

    private void UpdateDiagnostics(DocumentViewModel doc)
    {
        _diagnosticRenderer.Diagnostics = doc.Diagnostics;
        _tooltipLine = -1;
        Editor.TextArea.TextView.InvalidateVisual();
    }

    // Show the diagnostic message(s) for the line under the pointer.
    private void OnEditorPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_currentDocument is null || !_currentDocument.HasDiagnostics)
        {
            _tooltipLine = -1;
            if (ToolTip.GetIsOpen(Editor)) ToolTip.SetIsOpen(Editor, false);
            return;
        }

        var position = Editor.GetPositionFromPoint(e.GetPosition(Editor));
        var line = position?.Line ?? -1;
        if (line == _tooltipLine) return;
        _tooltipLine = line;

        var messages = _currentDocument.Diagnostics
            .Where(d => d.Line + 1 == line)
            .Select(d =>
            {
                var head = (d.Severity == DiagnosticSeverity.Error ? "✖ " : "⚠ ") + d.Message;
                return d.Hint is { } hint ? $"{head}\n    → {hint}" : head;
            })
            .ToList();

        if (messages.Count == 0)
        {
            if (ToolTip.GetIsOpen(Editor)) ToolTip.SetIsOpen(Editor, false);
            return;
        }

        ToolTip.SetTip(Editor, string.Join("\n", messages));
        ToolTip.SetIsOpen(Editor, true);
    }

    private void LoadTextFromDocument(DocumentViewModel doc)
    {
        _updatingFromEditor = true;
        try
        {
            Editor.Document = _texts.GetValue(doc, d => new TextDocument(d.SourceText));
        }
        finally
        {
            _updatingFromEditor = false;
        }
        if (Editor.Document.Text != doc.SourceText) ApplyExternalEdit(doc.SourceText); // changed while another tab was shown

        // AvaloniaEdit's LineNumberMargin sometimes ends up displaying only
        // the last digit of each line number (clipped from the left) when
        // word-wrap is enabled and the document is large. Forcing a re-measure
        // after the document has been replaced fixes it. We also set a
        // generous MinWidth so we never lose digits to a too-tight measure.
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var margin in Editor.TextArea.LeftMargins.OfType<Control>())
            {
                margin.MinWidth = 48;
                margin.InvalidateMeasure();
            }
            Editor.TextArea.InvalidateMeasure();
            Editor.TextArea.TextView.InvalidateMeasure();
        }, DispatcherPriority.Background);
    }

    /// <summary>Apply a change made outside the editor (preview edit, block or
    /// table command) to the same document as one replace of the differing
    /// middle, so the undo stack and caret survive (setting Text clears both).</summary>
    private void ApplyExternalEdit(string newText, UndoJoin join = UndoJoin.NewStep)
    {
        var history = Editor.Document.UndoStack;
        if (join == UndoJoin.UndoesLastStep && history.CanUndo)
        {
            _updatingFromEditor = true;
            try
            {
                history.Undo();
            }
            finally
            {
                _updatingFromEditor = false;
            }
            if (Editor.Document.Text == newText)
            {
                history.ClearRedoStack(); // given up: not to be redone
                return;
            }
            _updatingFromEditor = true;
            try
            {
                history.Redo(); // another step was the last: it stays
            }
            finally
            {
                _updatingFromEditor = false;
            }
        }
        if (join == UndoJoin.WithLastStep) history.StartContinuedUndoGroup(null);
        try
        {
            Replace(newText);
        }
        finally
        {
            if (join == UndoJoin.WithLastStep) history.EndUndoGroup();
        }
    }

    private void Replace(string newText)
    {
        var (start, oldEnd, newEnd) = BlockSourceEditing.Difference(Editor.Document.Text, newText);

        _updatingFromEditor = true;
        try
        {
            Editor.Document.Replace(start, oldEnd - start, newText[start..newEnd]);
        }
        finally
        {
            _updatingFromEditor = false;
        }
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_updatingFromEditor || _currentDocument is null)
            return;

        _currentDocument.SourceText = Editor.Text ?? string.Empty;
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_currentDocument is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(DocumentViewModel.SourceText):
                if (!_updatingFromEditor && Editor.Text != _currentDocument.SourceText)
                    ApplyExternalEdit(_currentDocument.SourceText, _currentDocument.ChangeUndo);
                break;

            case nameof(DocumentViewModel.FontSize):
                Editor.FontSize = _currentDocument.FontSize;
                break;

            case nameof(DocumentViewModel.Diagnostics):
                UpdateDiagnostics(_currentDocument);
                break;

            case nameof(DocumentViewModel.IsMarkdown):
                ApplyFormat(_currentDocument);
                break;
        }
    }

    private void OnCaretPositionChanged(object? sender, EventArgs e)
    {
        if (_currentDocument is { CursorOnPage: false }) TakeCursor();
    }

    /// <summary>The document's cursor is this caret, no longer a place on the page.</summary>
    public void TakeCursor()
    {
        if (_currentDocument is null)
            return;

        _currentDocument.CursorOnPage = false;
        _currentDocument.CursorLine = Editor.TextArea.Caret.Line;
        _currentDocument.CursorColumn = Editor.TextArea.Caret.Column;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (Application.Current is not null)
            Application.Current.ActualThemeVariantChanged -= OnThemeChanged;
    }

    /// <summary>
    /// Gives keyboard focus to the editor at <paramref name="caretOffset"/> (the
    /// start by default), so the first keystroke lands in the document (used for
    /// a freshly created doc; text typed on the empty screen leaves the caret after it).
    /// </summary>
    public void FocusEditor(int caretOffset = 0)
    {
        Editor.CaretOffset = Math.Clamp(caretOffset, 0, Editor.Document?.TextLength ?? 0);
        // Focus the TextArea (the actual input surface), not just the wrapper —
        // otherwise the first keystroke isn't routed into the document.
        Editor.TextArea.Focus();
    }

    /// <summary>Insert text at the caret and focus the editor — used by the
    /// syntax-reference panel.</summary>
    public void InsertAtCaret(string text)
    {
        var offset = Editor.CaretOffset;
        Editor.Document.Insert(offset, text);
        Editor.CaretOffset = offset + text.Length;
        Editor.TextArea.Focus();
    }

    /// <summary>
    /// Scrolls to the specified line number (0-based) and column (1-based) and positions the caret.
    /// </summary>
    public void ScrollToLine(int lineNumber, int column = 1)
    {
        // AvaloniaEdit uses 1-based line numbers
        var line = lineNumber + 1;
        if (line < 1) line = 1;
        if (line > Editor.Document.LineCount) line = Editor.Document.LineCount;

        var lineInfo = Editor.Document.GetLineByNumber(line);
        var offset = lineInfo.Offset + Math.Clamp(column - 1, 0, lineInfo.Length);
        Editor.CaretOffset = offset;
        Editor.ScrollTo(line, Math.Max(0, column - 1));
        Editor.TextArea.Focus(); // the input surface: the wrapper doesn't take the keyboard
    }
}
