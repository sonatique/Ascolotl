using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Ascolotl.App.Services;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Avalonia.Media;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Editing.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.Spelling;
using Ascolotl.Core.ViewModels;
using Ascolotl.Core.Resources;

namespace Ascolotl.App.Views;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _viewModel;
    private DocumentViewModel? _statusBarDoc;
    private readonly ContextMenu _problemMenu = new();
    private bool _syncingScroll;
    private bool _editorPaneHooked;
    private ScrollViewer? _editorScrollViewer;
    private AvaloniaEdit.TextEditor? _cachedTextEditor;
    private PreviewView? _cachedPreviewView;
    private bool _pendingNewDocFocus;
    private int _pendingNewDocCaret;
    private string? _typedSeed;
    private List<(KeyGesture Gesture, MenuItem Item)>? _menuGestures;

    static MainWindow()
    {
        // Screen readers say a menu item's key as the menu shows it ("Ctrl+/"), not by its key name
        // ("Ctrl+OemQuestion"): every menu item, the application's and the page's.
        MenuItem.InputGestureProperty.Changed.AddClassHandler<MenuItem>((item, _) =>
        {
            if (item.InputGesture is { } key) Avalonia.Automation.AutomationProperties.SetAcceleratorKey(item, key.ToString("p", null));
            else item.ClearValue(Avalonia.Automation.AutomationProperties.AcceleratorKeyProperty);
        });
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(DragDrop.DropEvent, OnDrop);
        // The text editors take dropped text only, and refuse files.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);

        // A word added to the dictionary or ignored loses its row here too.
        Action wordsChanged = () => Dispatcher.UIThread.Post(() => _viewModel?.RequestRender());
        Speller.Personal.Changed += wordsChanged;
        Closed += (_, _) => Speller.Personal.Changed -= wordsChanged;

        // The toolbar formats the editor that last had the keyboard.
        Tools.FormatRequested += command => OnFormatRequested(command);
        Tools.NewTableRequested += (rows, columns) => OnFormatRequested(FormatCommand.Table, (rows, columns));
        Tools.TableRequested += op =>
        {
            if (FormatTarget() is { } target && CompletionController.For(target) is { } assist) assist.Table(op);
            else if (_viewModel is not null) _viewModel.StatusText = Strings.StatusClickTextToFormat;
        };
        Tools.EditActionRequested += apply =>
            (apply ? _viewModel?.FlushPendingEdits : _viewModel?.CancelPendingEdits)?.Invoke();
        AddHandler(GotFocusEvent, OnAnyGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        // Before the editor, which binds some of them itself (Ctrl+I indents).
        AddHandler(KeyDownEvent, OnFormatKey, RoutingStrategies.Tunnel);
        // The welcome screen says "or just start typing": the first character starts a document.
        AddHandler(TextInputEvent, OnEmptyStateTextInput, RoutingStrategies.Tunnel);

        // Zoom gestures: Ctrl+wheel (also what Windows sends for a touchpad
        // pinch) and the macOS touchpad magnify gesture. Tunnel, so the
        // editor and preview don't also scroll.
        AddHandler(PointerWheelChangedEvent, OnZoomWheel, RoutingStrategies.Tunnel);
        AddHandler(Gestures.PointerTouchPadGestureMagnifyEvent, OnZoomMagnify, RoutingStrategies.Tunnel);

        // When the window is maximized on Windows 11, the OS reserves a few
        // logical pixels at every edge for invisible resize-handle hit-testing.
        // With ExtendClientAreaToDecorationsHint that band sits INSIDE our
        // drawing area, so content drawn at the very edge (the header row at
        // top, the status bar at bottom) gets clipped. Compensate by insetting
        // the whole content by Window.OffScreenMargin while maximized.
        // WindowState and OffScreenMargin update on SEPARATE ticks during a
        // maximize: WindowState changes first, OffScreenMargin a moment later.
        // Both must trigger the update, else we read a stale (=0) margin.
        this.PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty || e.Property == OffScreenMarginProperty)
                UpdateMaximizeInsets();
        };
        UpdateMaximizeInsets();

        // Header drag region: empty space on the menu/tab row drags the
        // window, and a double-click toggles maximize (standard gestures).
        TitleDragArea.PointerPressed += OnTitleDragPressed;
        AppIcon.PointerPressed += OnAppIconPressed;

        // The view switch shows its shortcuts: key names, nothing to translate.
        foreach (var button in ModeSwitch.Children.OfType<Button>())
            ToolTip.SetTip(button, CommandKey.Text($"Ctrl+{Array.IndexOf(ViewKeys, (EditorMode)button.CommandParameter!) + 1}"));

        // A click on an outline row goes to its section; a problem row to its line.
        OutlineList.Tapped += OnOutlineItemTapped;
        // On the press, not the tap: a press on another row while one is open would select it and open it
        // there with the old problem's buttons, and that change under the pointer cancels the tap.
        ProblemsList.AddHandler(PointerPressedEvent, OnProblemItemPressed, RoutingStrategies.Tunnel);
        ProblemsList.SelectionChanged += (_, _) =>
        {
            // The keys moved the selection away from the open problem: its buttons must not go with it.
            if (_viewModel is { IsProblemOpen: true, CurrentProblem: { } open } vm && ProblemsList.SelectedIndex >= 0
                && MainWindowViewModel.IndexOfProblem(vm.Problems, open) != ProblemsList.SelectedIndex)
                vm.CloseProblemCommand.Execute(null);
        };
        SpellingList.Tapped += OnSpellingItemTapped;

        // A sidebar dragged wide stays inside a narrower window, and widens again with it.
        OuterGrid.SizeChanged += (_, e) => OuterGrid.ColumnDefinitions[2].MaxWidth =
            Math.Max(120, e.NewSize.Width - OuterGrid.ColumnDefinitions[0].MinWidth - Math.Max(SidebarSplitter.Width, SidebarSplitter.MinWidth));

        // Sidebar section switcher + project tree navigation
        SidebarOutlineTab.PointerPressed += (_, _) => SetSidebarFilesActive(false);
        SidebarFilesTab.PointerPressed += (_, _) => SetSidebarFilesActive(true);
        ProjectTree.DoubleTapped += OnProjectTreeDoubleTapped;
        // The same from the keyboard: Enter switches, goes to a section or opens a file; Esc goes back.
        SidebarOutlineTab.KeyDown += (_, e) => OnSidebarKey(e, () => SetSidebarFilesActive(false), space: true);
        SidebarFilesTab.KeyDown += (_, e) => OnSidebarKey(e, () => SetSidebarFilesActive(true), space: true);
        OutlineList.KeyDown += (_, e) => OnSidebarKey(e, () => _viewModel?.NavigateToOutlineItemCommand.Execute(OutlineList.SelectedItem));
        ProblemsList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _viewModel is { IsProblemOpen: true } vm)
            {
                vm.CloseProblemCommand.Execute(null); // Esc closes the open problem first, then leaves the list
                e.Handled = true;
            }
            else
                OnSidebarKey(e, () =>
                {
                    _viewModel?.ToggleProblemCommand.Execute(ProblemsList.SelectedItem);
                    // Opened from the keyboard: it stays in the list, for the row's menu (its fix) and Esc.
                    if (_viewModel?.IsProblemOpen == true)
                        Dispatcher.UIThread.Post(() => (ProblemsList.ContainerFromItem(ProblemsList.SelectedItem!) as Control)?.Focus(),
                            DispatcherPriority.ApplicationIdle);
                });
        };
        ProblemsList.ContextRequested += OnProblemsContextRequested;
        SpellingList.KeyDown += (_, e) => OnSidebarKey(e, () => _viewModel?.NavigateToSpellingCommand.Execute(SpellingList.SelectedItem));
        SpellingList.ContextRequested += OnProblemsContextRequested;

        // F8 and Shift+F8 walk the list the keyboard is in.
        ProblemsList.GotFocus += (_, _) => SetSpellingInFront(false);
        SpellingList.GotFocus += (_, _) => SetSpellingInFront(true);
        ProjectTree.KeyDown += (_, e) => OnSidebarKey(e, () => OnProjectTreeDoubleTapped(null, e));

        // A height saved on a taller window gives way to the outline's room here.
        OutlinePane.SizeChanged += (_, _) => ClampPaneHeights();

        // Each list's top edge drags its height.
        foreach (var handle in new[] { ProblemsResizeHandle, SpellingResizeHandle })
        {
            handle.PointerPressed += OnPaneResizePressed;
            handle.PointerMoved += OnPaneResizeMoved;
            handle.PointerReleased += OnPaneResizeReleased;
            handle.PointerCaptureLost += (_, _) => _resizePane = null; // a drag the OS took away
        }

        // The menu-bar set of the application menus (the hamburger holds the
        // other). Its menus join the bar here, before they've ever been shown.
        var bar = new AppMenus();
        foreach (var menu in bar.Items.OfType<MenuItem>().ToList())
        {
            bar.Items.Remove(menu);
            MainMenu.Items.Add(menu);
            _barMenus.Add(menu);
        }
        _menuSets = [HamburgerMenuItem, bar];
        AppMenus.ShowPlatformKeys(_barMenus.Prepend<MenuItem>(HamburgerMenuItem));

        // Export profiles management
        foreach (var set in _menuSets.Append(Tools.Menus))
            set.ManageExportProfilesItem.Click += OnManageExportProfiles;

        // Tab middle-click
        DocumentTabStrip.PointerPressed += OnTabStripPointerPressed;

        // Many tabs: the wheel scrolls the strip, and the all-tabs button
        // appears once the tabs no longer fit.
        TabScroll.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
        TabScroll.ScrollChanged += (_, _) => AllTabsButton.IsVisible = TabScroll.Extent.Width > TabScroll.Viewport.Width + 1;
        AllTabsButton.Click += OnAllTabsClick;

        // Command palette keyboard routing
        CommandPaletteFilter.KeyDown += OnCommandPaletteKeyDown;

        // Click outside command palette to close
        CommandPaletteBackdrop.PointerPressed += OnCommandPaletteBackdropPressed;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.RecentFiles.CollectionChanged -= OnRecentFilesChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.NavigateToLineRequested -= OnNavigateToLine;
            _viewModel.NavigateToLineColumnRequested -= OnNavigateToLineColumn;
            _viewModel.PreferencesRequested -= OnPreferencesRequested;
            _viewModel.FindInFilesRequested -= OnFindInFilesRequested;
            _viewModel.QuickOpenRequested -= OnQuickOpenRequested;
            _viewModel.GoToLineRequested -= OnGoToLineRequested;
            _viewModel.NewDocumentCreated -= OnNewDocumentCreated;
            _viewModel.SwitchPaneRequested -= OnSwitchPaneRequested;
            _viewModel.CommandPalette.PropertyChanged -= OnOverlayChanged;
            _viewModel.SyntaxReference.PropertyChanged -= OnSyntaxReferenceChanged;
            _viewModel.SyntaxReference.ShowRequested -= ShowSyntaxReference;
            _viewModel.KeyboardShortcutsRequested -= ShowKeyboardShortcuts;
            _viewModel.UndoRequested -= OnUndoRequested;
            _viewModel.ExportProfilesChanged -= RebuildExportMenu;
        }

        _viewModel = DataContext as MainWindowViewModel;

        if (_viewModel is not null)
        {
            _viewModel.RecentFiles.CollectionChanged += OnRecentFilesChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.NavigateToLineRequested += OnNavigateToLine;
            _viewModel.NavigateToLineColumnRequested += OnNavigateToLineColumn;
            _viewModel.PreferencesRequested += OnPreferencesRequested;
            _viewModel.FindInFilesRequested += OnFindInFilesRequested;
            _viewModel.QuickOpenRequested += OnQuickOpenRequested;
            _viewModel.GoToLineRequested += OnGoToLineRequested;
            _viewModel.NewDocumentCreated += OnNewDocumentCreated;
            _viewModel.SwitchPaneRequested += OnSwitchPaneRequested;
            _viewModel.CommandPalette.PropertyChanged += OnOverlayChanged;
            _viewModel.SyntaxReference.PropertyChanged += OnSyntaxReferenceChanged;
            _viewModel.SyntaxReference.ShowRequested += ShowSyntaxReference;
            _viewModel.KeyboardShortcutsRequested += ShowKeyboardShortcuts;
            _viewModel.UndoRequested += OnUndoRequested;
            RebuildRecentFilesMenu(_viewModel);
            UpdateEditorLayout(_viewModel.EditorMode);
            UpdateSidebarColumn();
            UpdateStatusBarExtras();
            ApplyMenuMode(_viewModel.HamburgerMenu);
            UpdateSidebarTabs();
            SyncProblemSelection();
            _viewModel.ExportProfilesChanged += RebuildExportMenu;
            RebuildExportMenu();
        }
    }

    // The application menus exist twice (see AppMenus): inside the hamburger and
    // as the menu bar. Showing one set never moves menus between parents, which
    // Avalonia can't do safely once a menu has been opened.
    private readonly List<MenuItem> _barMenus = [];
    private AppMenus[] _menuSets = [];

    private void ApplyMenuMode(bool hamburger)
    {
        // The switch is clicked inside an open menu: close it first.
        MainMenu.Close();
        HamburgerMenuItem.IsVisible = hamburger;
        foreach (var menu in _barMenus)
            menu.IsVisible = !hamburger;
    }

    private void OnRecentFilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel is not null)
            RebuildRecentFilesMenu(_viewModel);
    }

    // --- Export profiles ---

    private readonly Dictionary<ItemCollection, List<Control>> _exportProfileMenuItems = [];

    /// <summary>Profile entries live at the top of the Export submenu, above
    /// the raw format items, so the one-click path is the shortest one.</summary>
    private void RebuildExportMenu()
    {
        foreach (var items in _menuSets.Select(s => s.ExportMenu.Items).Append(Tools.ExportItems))
            RebuildExportMenu(items);
    }

    private void RebuildExportMenu(ItemCollection exportMenu)
    {
        if (_exportProfileMenuItems.TryGetValue(exportMenu, out var previous))
            foreach (var item in previous)
                exportMenu.Remove(item);
        var added = _exportProfileMenuItems[exportMenu] = [];

        if (_viewModel is null || _viewModel.ExportProfiles.Count == 0)
            return;

        var index = 0;
        foreach (var profile in _viewModel.ExportProfiles)
        {
            var item = new MenuItem
            {
                Header = profile.Name.Replace("_", "__"), // "_" marks access keys in menu headers
                Command = _viewModel.ExportWithProfileCommand,
                CommandParameter = profile,
            };
            ToolTip.SetTip(item,
                $"{profile.Format.DisplayName()} · {profile.Theme.DisplayName()} → {profile.OutputFolder ?? Strings.ProfileNextToDocument}");
            added.Add(item);
            exportMenu.Insert(index++, item);
        }

        var separator = new Separator();
        added.Add(separator);
        exportMenu.Insert(index, separator);
    }

    private async void OnManageExportProfiles(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null) return;

        var dialog = new ExportProfilesDialog(_viewModel.ExportProfiles);
        await dialog.ShowDialog(this);

        // The dialog edits the collection in place; persist + rebuild.
        _viewModel.NotifyExportProfilesChanged();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null) return;

        if (e.PropertyName == nameof(MainWindowViewModel.EditorMode))
        {
            UpdateEditorLayout(_viewModel.EditorMode);
            // A pane the old mode hid only gets its view now: hook it for scroll sync.
            if (_editorScrollViewer is null || _cachedPreviewView is null)
                Dispatcher.UIThread.Post(HookEditorScroll, DispatcherPriority.Loaded);
        }

        if (e.PropertyName is nameof(MainWindowViewModel.FocusMode) or nameof(MainWindowViewModel.TypewriterMode) or nameof(MainWindowViewModel.EditorMode))
            FindDescendant<SourceEditorView>(EditorPane)?.ShowWriting();

        if (e.PropertyName == nameof(MainWindowViewModel.ShowOutlinePane))
        {
            UpdateSidebarColumn();
            Dispatcher.UIThread.Post(FocusSidebarOrDocument, DispatcherPriority.Background);
        }

        // A list shown or hidden leaves the other one's cap due again.
        if (e.PropertyName is nameof(MainWindowViewModel.ShowProblemsPane) or nameof(MainWindowViewModel.ShowSpellingPane))
            Dispatcher.UIThread.Post(ClampPaneHeights, DispatcherPriority.Loaded);

        if (e.PropertyName is nameof(MainWindowViewModel.EditorMode) or nameof(MainWindowViewModel.InPlaceEditOpen)
            or nameof(MainWindowViewModel.SelectedDocument))
            Dispatcher.UIThread.Post(UpdateTableTools); // after the layout the change brings

        if (e.PropertyName is nameof(MainWindowViewModel.EditorMode)
            or nameof(MainWindowViewModel.SelectedDocument))
        {
            UpdateStatusBarExtras();
            Dispatcher.UIThread.Post(GiveThePageAnIdleKeyboard, DispatcherPriority.Background);
        }

        if (e.PropertyName is nameof(MainWindowViewModel.IsProblemOpen) or nameof(MainWindowViewModel.CurrentProblemFix)
            or nameof(MainWindowViewModel.CurrentProblem))
            Dispatcher.UIThread.Post(FitOpenProblem, DispatcherPriority.Loaded);

        // Keep the selected tab in view when the tabs overflow.
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedDocument) && _viewModel.SelectedDocument is { } shown)
            Dispatcher.UIThread.Post(() => DocumentTabStrip.ContainerFromItem(shown)?.BringIntoView());

        if (e.PropertyName == nameof(MainWindowViewModel.SelectedDocument))
            Dispatcher.UIThread.Post(RevealActiveDocumentInProjectTree, DispatcherPriority.Loaded);

        if (e.PropertyName is nameof(MainWindowViewModel.CurrentProblem) or nameof(MainWindowViewModel.Problems))
            Dispatcher.UIThread.Post(() => SyncProblemSelection(), DispatcherPriority.Loaded);

        if (e.PropertyName is nameof(MainWindowViewModel.CurrentSpelling) or nameof(MainWindowViewModel.SpellingProblems))
            Dispatcher.UIThread.Post(() => SyncSpellingSelection(), DispatcherPriority.Loaded);

        if (e.PropertyName == nameof(MainWindowViewModel.ActiveOutlineItem))
            Dispatcher.UIThread.Post(ShowActiveOutlineItem, DispatcherPriority.Loaded);

        if (e.PropertyName == nameof(MainWindowViewModel.PreviewFitWidth) && _viewModel.SelectedDocument is { } fitDoc)
            ZoomText.Text = ZoomLabel(fitDoc);

        if (e.PropertyName == nameof(MainWindowViewModel.HamburgerMenu))
            ApplyMenuMode(_viewModel.HamburgerMenu);

        if (e.PropertyName is nameof(MainWindowViewModel.SidebarFilesActive)
            or nameof(MainWindowViewModel.HasProject))
        {
            UpdateSidebarTabs();
            if (_viewModel.SidebarFilesActive)
                Dispatcher.UIThread.Post(RevealActiveDocumentInProjectTree, DispatcherPriority.Loaded);
        }
    }

    // --- Project sidebar ---

    private void OnSidebarKey(KeyEventArgs e, Action enter, bool space = false)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Enter || space && e.Key == Key.Space) enter();
        else if (e.Key == Key.Escape) FocusDocument();
        else return;
        e.Handled = true;
    }

    /// <summary>The sidebar takes the keyboard as it opens, and hands it back to the document as it closes.</summary>
    private void FocusSidebarOrDocument()
    {
        if (_viewModel?.ShowOutlinePane == true) FocusSidebar();
        else if (FocusManager?.GetFocusedElement() is null or Visual { IsEffectivelyVisible: false }) FocusDocument();
    }

    /// <summary>The sidebar's selected row, or its first one.</summary>
    private void FocusSidebar()
    {
        var files = _viewModel?.SidebarFilesActive == true;
        var row = files
            ? ProjectTree.SelectedItem is { } file ? ProjectTree.TreeContainerFromItem(file) : ProjectTree.ContainerFromIndex(0)
            : OutlineList.ContainerFromIndex(Math.Max(0, OutlineList.SelectedIndex));
        (row ?? (files ? ProjectTree : OutlineList)).Focus(NavigationMethod.Tab);
    }

    private void SetSidebarFilesActive(bool filesActive)
    {
        if (_viewModel is not null)
            _viewModel.SidebarFilesActive = filesActive;
    }

    /// <summary>The active sidebar tab reads full-strength; the inactive one
    /// stays muted — the same quiet emphasis the status bar uses.</summary>
    private void UpdateSidebarTabs()
    {
        if (_viewModel is null) return;

        Avalonia.Media.IBrush? Brush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var v) ? v as Avalonia.Media.IBrush : null;

        var active = Brush("ForgeTextBrush");
        var muted = Brush("ForgeTextMutedBrush");
        if (active is null || muted is null) return;

        var files = _viewModel.SidebarFilesActive;
        SidebarOutlineTab.Foreground = files ? muted : active;
        SidebarFilesTab.Foreground = files ? active : muted;
    }

    private async void OnProjectTreeDoubleTapped(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        if (ProjectTree.SelectedItem is ProjectNode { IsDirectory: false } node)
            await _viewModel.OpenFileByPathAsync(node.FullPath);
    }

    private void UpdateMaximizeInsets()
    {
        // While maximized the OS reserves a few off-screen pixels at every edge
        // for the invisible resize band. With ExtendClientAreaToDecorationsHint
        // that band sits inside our drawing area, so content at the very edge —
        // the header row at top, the status bar at bottom — gets clipped. Inset
        // the whole content by OffScreenMargin to push it into the visible area.
        var maximized = WindowState == WindowState.Maximized;
        ContentDockPanel.Margin = maximized ? OffScreenMargin : default;
    }

    // The source editor, or an in-place block editor in the preview.
    private TextEditor? _formatTarget;

    private void OnAnyGotFocus(object? sender, GotFocusEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<TextEditor>(includeSelf: true) is { } editor
            && CompletionController.For(editor) is not null)
            _formatTarget = editor;
        if (e.Source is Visual focused && Regions.FirstOrDefault(r => r.IsVisualAncestorOf(focused)) is { } region)
        {
            _lastRegion = region;
            if (region != OutlinePane) _pageHadKeyboard = region == PreviewPane;
        }
        UpdateTableTools();
    }

    // F6's round: the source, the page and the sidebar, those shown.
    private Control[] Regions => [EditorPane, PreviewPane, OutlinePane];

    // Where the keyboard was last: the menu or the palette has it when their F6 runs.
    private Control? _lastRegion;
    private bool _pageHadKeyboard; // of the source and the page

    private void OnSwitchPaneRequested() =>
        Dispatcher.UIThread.Post(() => SwitchPane(_lastRegion), DispatcherPriority.Input); // once the menu has closed

    /// <summary>F6 (Shift+F6 backwards): the keyboard goes on to the next of the source, the page and the sidebar.</summary>
    private void SwitchPane(Control? from, int step = 1)
    {
        var shown = Regions.Where(r => r.IsVisible).ToList();
        if (shown.Count == 0) return;
        var at = shown.IndexOf(from!);
        if (at < 0) at = step > 0 ? -1 : 0; // from elsewhere: the first, or backwards the last
        var next = shown[(at + step + shown.Count) % shown.Count];
        if (next == OutlinePane) FocusSidebar();
        else FocusDocument(page: next == PreviewPane);
    }

    /// <summary>The source or the page, the one the keyboard was last in unless told.</summary>
    private void FocusDocument(bool? page = null)
    {
        if (PreviewPane.IsVisible && ((page ?? _pageHadKeyboard) || !EditorPane.IsVisible))
            FindDescendant<PreviewView>(PreviewPane)?.FocusPage();
        else
            FindDescendant<SourceEditorView>(EditorPane)?.Editor.TextArea.Focus();
    }

    /// <summary>The editor the toolbar acts on. A closed in-place editor has left
    /// the window; the split view falls back to its source editor.</summary>
    private TextEditor? FormatTarget()
        => _formatTarget is { IsEffectivelyVisible: true } last && last.GetVisualRoot() == this ? last
            : _viewModel?.EditorMode == EditorMode.Split ? EditorPane.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault()
            : null;

    private TextEditor? _caretWatched;

    /// <summary>Show the table tools while the toolbar's editor has its caret in a table.</summary>
    private void UpdateTableTools()
    {
        var target = FormatTarget();
        if (_caretWatched != target)
        {
            if (_caretWatched is not null) _caretWatched.TextArea.Caret.PositionChanged -= OnTargetCaretMoved;
            _caretWatched = target;
            if (target is not null) target.TextArea.Caret.PositionChanged += OnTargetCaretMoved;
        }
        Tools.InTable = target is not null && CompletionController.For(target)?.InTable == true;
    }

    private void OnTargetCaretMoved(object? sender, EventArgs e) => UpdateTableTools();

    private void OnFormatRequested(FormatCommand command, (int Rows, int Columns)? size = null)
    {
        if (_viewModel is null) return;
        var target = FormatTarget();
        if (target is null || CompletionController.For(target) is not { } assist)
        {
            _viewModel.StatusText = Strings.StatusClickTextToFormat;
            return;
        }
        assist.Format(command, size);
    }

    private GridLength _sidebarWidth = new(220);

    /// <summary>The sidebar's width, also while it is hidden; App keeps it across runs.</summary>
    public double SidebarWidth
    {
        get => GivenWidth(OuterGrid.ColumnDefinitions[2]) is > 0 and var w ? w : _sidebarWidth.Value;
        set
        {
            if (value is not (>= 120 and <= 4000)) return; // the settings file can hold anything
            _sidebarWidth = new GridLength(value);
            var col = OuterGrid.ColumnDefinitions[2];
            if (col.Width.Value > 0) col.Width = _sidebarWidth;
        }
    }

    // The width the splitter gave the column, not what a narrow window leaves of it.
    private static double GivenWidth(ColumnDefinition col) => col.Width.IsAbsolute ? col.Width.Value : col.ActualWidth;

    // The column holds the sidebar's width, so the splitter resizes it; a hidden sidebar takes none.
    private void UpdateSidebarColumn()
    {
        var col = OuterGrid.ColumnDefinitions[2];
        if (GivenWidth(col) is > 0 and var w) _sidebarWidth = new GridLength(w);
        var show = _viewModel?.ShowOutlinePane == true;
        col.MinWidth = show ? 120 : 0;
        col.Width = show ? _sidebarWidth : new GridLength(0);
    }

    private Border? _resizePane;
    private double _resizeStartY;
    private double _resizeStartHeight;

    /// <summary>The problems list's height, about five rows until dragged, kept by App across runs.</summary>
    public double ProblemsPaneHeight
    {
        get => ProblemsPane.Height;
        set
        {
            if (value is < 60 or > 4000) return; // the settings file can hold anything
            ProblemsPane.MaxHeight = double.PositiveInfinity;
            ProblemsPane.Height = value;
        }
    }

    /// <summary>The spelling list's height, about five rows until dragged, kept by App across runs.</summary>
    public double SpellingPaneHeight
    {
        get => SpellingPane.Height;
        set
        {
            if (value is < 60 or > 4000) return;
            SpellingPane.MaxHeight = double.PositiveInfinity;
            SpellingPane.Height = value;
        }
    }

    /// <summary>An open problem is taller than a row: the list grows to show all of it, up to the room
    /// the sidebar has, and goes back to its height once it closes.</summary>
    private void FitOpenProblem()
    {
        ProblemsPane.MinHeight = 0;
        if (_viewModel is not { IsProblemOpen: true } || ProblemsList.SelectedItem is not { } open
            || ProblemsList.ContainerFromItem(open) is not ListBoxItem row) return;
        UpdateLayout();
        var around = ProblemsPane.Bounds.Height - ProblemsList.Bounds.Height;
        ProblemsPane.MinHeight = Math.Min(around + row.Bounds.Height + 2, MaxPaneHeight(ProblemsPane));
        UpdateLayout();
        row.BringIntoView();
    }

    // The outline keeps its own room, however small the window, and the other
    // list keeps the height it was given.
    private double MaxPaneHeight(Border pane)
    {
        var other = ReferenceEquals(pane, ProblemsPane)
            ? (SpellingPane.IsVisible ? SpellingPane.Bounds.Height : 0)
            : (ProblemsPane.IsVisible ? ProblemsPane.Bounds.Height : 0);
        return Math.Max(60, OutlinePane.Bounds.Height - SidebarHeader.Bounds.Height - 120 - other);
    }

    // A cap, not a new height: a window made taller again gives the dragged height back.
    private void ClampPaneHeights()
    {
        ProblemsPane.MaxHeight = MaxPaneHeight(ProblemsPane);
        SpellingPane.MaxHeight = MaxPaneHeight(SpellingPane);
    }

    private void OnPaneResizePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || sender is not Border handle) return;
        _resizePane = ReferenceEquals(handle, SpellingResizeHandle) ? SpellingPane : ProblemsPane;
        _resizeStartY = e.GetPosition(this).Y;
        _resizeStartHeight = _resizePane.Bounds.Height;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnPaneResizeMoved(object? sender, PointerEventArgs e)
    {
        if (_resizePane is not { } pane) return;
        pane.MaxHeight = double.PositiveInfinity;
        pane.Height = Math.Clamp(_resizeStartHeight - (e.GetPosition(this).Y - _resizeStartY), 60, MaxPaneHeight(pane));
        e.Handled = true;
    }

    private void OnPaneResizeReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizePane is null) return;
        _resizePane = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private ScrollViewer? ProblemsScrollViewer =>
        ProblemsList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private ScrollViewer? SpellingScrollViewer =>
        SpellingList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    /// <summary>The current problem's row: selected, and scrolled into view when far off.</summary>
    private void SyncProblemSelection(bool reveal = true)
        => SyncSelection(ProblemsList, _viewModel?.Problems ?? [], _viewModel?.CurrentProblem, reveal);

    /// <summary>The current misspelling's row: selected, and scrolled into view when far off.</summary>
    private void SyncSpellingSelection(bool reveal = true)
        => SyncSelection(SpellingList, _viewModel?.SpellingProblems ?? [], _viewModel?.CurrentSpelling, reveal);

    /// <summary>The row <paramref name="current"/> stands for is selected; a row the user
    /// picked stays put while typing, and only one that left the list is dropped.</summary>
    private static void SyncSelection(ListBox list, IReadOnlyList<DocumentDiagnostic> shown, DocumentDiagnostic? current, bool reveal)
    {
        // By position: two identical problems (a file included twice) are equal records.
        var index = current is { } visited ? MainWindowViewModel.IndexOfProblem(shown, visited) : -1;
        if (index >= 0)
            list.SelectedIndex = index;
        else if (list.SelectedItem is { } selected && !shown.Contains(selected))
            list.SelectedItem = null;

        if (reveal && list.SelectedIndex is >= 0 and var row)
            Dispatcher.UIThread.Post(() => list.ContainerFromIndex(row)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>A problem row's right-click menu: a misspelling's suggestions, add and ignore,
    /// then its message or its place, for pasting elsewhere.</summary>
    private void OnProblemsContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is not DocumentDiagnostic problem) return;

        if (problem.IsSpelling && _viewModel is { } vm)
            vm.SpellingInFront = true; // F8 follows the list the user is acting on

        var items = new List<Control>();
        if (problem.IsSpelling && _viewModel?.SelectedDocument is { } doc)
        {
            var word = problem.Message;
            var language = SpellingDiagnostics.Language(doc.SourceText, doc.IsMarkdown);
            var speller = Speller.For(language);
            var suggestions = speller?.Suggest(word) ?? [];
            if (suggestions.Count == 0)
                items.Add(new MenuItem { Header = Strings.SpellingNoSuggestions, IsEnabled = false });
            else
                foreach (var suggestion in suggestions)
                {
                    var item = new MenuItem { Header = suggestion, FontWeight = FontWeight.SemiBold };
                    item.Click += (_, _) => ApplySpellingSuggestion(doc, problem, suggestion);
                    items.Add(item);
                }
            var add = new MenuItem { Header = Strings.MenuAddToDictionary };
            add.Click += (_, _) => Speller.Personal.Add(word, language);
            var ignore = new MenuItem { Header = Strings.MenuIgnoreWord };
            ignore.Click += (_, _) => Speller.Personal.Ignore(word, language);
            items.Add(new Separator());
            items.AddRange([add, ignore, new Separator()]);
        }

        if (!problem.IsSpelling && !problem.IsUnanchored && _viewModel is { SelectedDocument: { } shown } window)
        {
            if (ProblemAdvice.Fix(problem, shown.SourceText) is { } fix)
            {
                var apply = new MenuItem { Header = fix.Label, FontWeight = FontWeight.SemiBold };
                apply.Click += (_, _) => window.ApplyProblemFixCommand.Execute(problem);
                items.Add(apply);
            }
            var source = new MenuItem { Header = Strings.ProblemShowInSource };
            source.Click += (_, _) => window.ShowProblemInSourceCommand.Execute(problem);
            items.AddRange([source, new Separator()]);
        }

        var message = new MenuItem { Header = Strings.CopyProblemMessage };
        message.Click += async (_, _) => await CopyProblemTextAsync(problem.Message);

        var where = ProblemLocationText(problem);
        var location = new MenuItem { Header = Strings.CopyProblemLocation, IsEnabled = where.Length > 0 };
        if (where.Length > 0)
            location.Click += async (_, _) => await CopyProblemTextAsync(where);

        items.AddRange([message, location]);

        _problemMenu.ItemsSource = items;
        _problemMenu.Open(sender as Control ?? ProblemsList);
        e.Handled = true;
    }

    /// <summary>Replaces the misspelled word a suggestion stands for, at its source position.</summary>
    private static void ApplySpellingSuggestion(DocumentViewModel doc, DocumentDiagnostic problem, string suggestion)
    {
        var text = doc.SourceText;
        var offset = OffsetOfSourceLine(text, problem.Line, problem.StartColumn);
        var length = problem.EndColumn - problem.StartColumn;
        if (length <= 0) length = problem.Message.Length;
        if (offset < 0 || offset + length > text.Length || text.Substring(offset, length) != problem.Message)
        {
            // The diagnostic's coordinates no longer line up (an edit landed in
            // between): find the word on its line instead of guessing.
            var lineStart = offset < 0 ? 0 : offset;
            while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
            var lineEnd = text.IndexOf('\n', lineStart);
            if (lineEnd < 0) lineEnd = text.Length;
            var found = text.IndexOf(problem.Message, lineStart, lineEnd - lineStart, StringComparison.Ordinal);
            if (found < 0) return;
            offset = found;
            length = problem.Message.Length;
        }
        doc.SourceText = text.Substring(0, offset) + suggestion + text.Substring(offset + length);
    }

    /// <summary>Character offset of the (0-based) <paramref name="line"/>'s <paramref name="column"/> (1-based).</summary>
    private static int OffsetOfSourceLine(string text, int line, int column)
    {
        var i = 0;
        var currentLine = 0;
        while (currentLine < line && i < text.Length)
        {
            if (text[i] == '\n') currentLine++;
            i++;
        }
        var col = 1;
        while (col < column && i < text.Length && text[i] != '\n')
        {
            i++;
            col++;
        }
        return i;
    }

    private async Task CopyProblemTextAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    /// <summary>The document's path and line, or the include's own; empty when the parser gave no place.</summary>
    private string ProblemLocationText(DocumentDiagnostic problem)
    {
        if (problem.SourceFile is { } file) return $"{file}:{problem.SourceFileLine}";
        if (problem.IsUnanchored) return "";
        var path = _viewModel?.SelectedDocument?.FilePath;
        return path is { Length: > 0 } ? $"{path}:{problem.Line + 1}" : problem.Location;
    }

    /// <summary>The outline follows the caret: its section's row is selected and in view.</summary>
    private void ShowActiveOutlineItem()
    {
        var active = _viewModel?.ActiveOutlineItem;
        OutlineList.SelectedItem = active is not null && OutlineList.Items.Contains(active) ? active : null;
        if (OutlineList.SelectedItem is { } shown)
            Dispatcher.UIThread.Post(() => OutlineList.ContainerFromItem(shown)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    /// <summary>Selects the open document in the Files tree, expanding the folders above it.</summary>
    private void RevealActiveDocumentInProjectTree()
    {
        if (_viewModel is not { SidebarFilesActive: true } vm ||
            vm.SelectedDocument?.FilePath is not { Length: > 0 } path)
            return;

        var trail = new List<ProjectNode>();
        if (!TryPathTo(vm.ProjectRoots, path, trail)) return;

        // The tree binds each row's expansion to the model, so the folders open without
        // waiting for their containers; the selection needs no container either.
        foreach (var folder in trail.Take(trail.Count - 1))
            folder.IsExpanded = true;
        ProjectTree.SelectedItem = trail[^1];
        Dispatcher.UIThread.Post(() =>
        {
            if (ProjectTree.TreeContainerFromItem(trail[^1]) is { } row)
                row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private static bool TryPathTo(IEnumerable<ProjectNode> nodes, string path, List<ProjectNode> trail)
    {
        foreach (var node in nodes)
        {
            trail.Add(node);
            if (!node.IsDirectory && SamePath(node.FullPath, path)) return true;
            if (node.IsDirectory && TryPathTo(node.Children, path, trail)) return true;
            trail.RemoveAt(trail.Count - 1);
        }
        return false;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private void UpdateEditorLayout(EditorMode mode)
    {
        var cols = ContentGrid.ColumnDefinitions;
        // Hidden under the page, the source kept no position of its own: the page's is the tab's.
        if (mode is not (EditorMode.Wysiwyg or EditorMode.Read) && !EditorPane.IsVisible)
            FindDescendant<SourceEditorView>(EditorPane)?.ShowTopLine();

        switch (mode)
        {
            case EditorMode.Source:
                // The page is hidden: the keyboard goes to the source.
                if (PreviewPane.IsKeyboardFocusWithin)
                    FindDescendant<SourceEditorView>(EditorPane)?.Editor.TextArea.Focus();
                EditorPane.IsVisible = true;
                Splitter.IsVisible = false;
                PreviewPane.IsVisible = false;
                cols[0].Width = new GridLength(1, GridUnitType.Star);
                cols[1].Width = new GridLength(0);
                cols[2].Width = new GridLength(0);
                break;

            case EditorMode.Wysiwyg:
            case EditorMode.Read: // the same page, to read
                // Preview-only: the source pane is hidden but stays in the
                // tree — it remains the single source of truth that in-place
                // block edits splice into. It can't keep the keyboard: the page takes it.
                if (EditorPane.IsKeyboardFocusWithin)
                    FindDescendant<PreviewView>(PreviewPane)?.FocusPage();
                EditorPane.IsVisible = false;
                // Built even if never shown: it holds the tab's history, which Ctrl+Z on the page undoes.
                EditorPane.ApplyTemplate();
                Splitter.IsVisible = false;
                PreviewPane.IsVisible = true;
                cols[0].Width = new GridLength(0);
                cols[1].Width = new GridLength(0);
                cols[2].Width = new GridLength(1, GridUnitType.Star);
                break;

            case EditorMode.Split:
            default:
                EditorPane.IsVisible = true;
                Splitter.IsVisible = true;
                PreviewPane.IsVisible = true;
                cols[0].Width = new GridLength(1, GridUnitType.Star);
                cols[1].Width = GridLength.Auto;
                cols[2].Width = new GridLength(1, GridUnitType.Star);
                break;
        }
    }

    private void UpdateStatusBarExtras()
    {
        if (_viewModel is null) return;

        // Unsubscribe from the previous document to avoid leak
        if (_statusBarDoc is not null)
        {
            _statusBarDoc.PropertyChanged -= OnSelectedDocPropertyChanged;
            _statusBarDoc = null;
        }

        var doc = _viewModel.SelectedDocument;
        if (doc is not null)
        {
            ZoomText.Text = ZoomLabel(doc);
            CursorPositionText.Text = string.Format(Strings.CursorPosition, doc.CursorLine, doc.CursorColumn);

            _statusBarDoc = doc;
            _statusBarDoc.PropertyChanged += OnSelectedDocPropertyChanged;
        }
        else
        {
            ZoomText.Text = "100%";
            CursorPositionText.Text = Strings.Ln1Col1;
        }
    }

    private void OnSelectedDocPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DocumentViewModel doc) return;

        if (e.PropertyName == nameof(DocumentViewModel.CursorLine)
            || e.PropertyName == nameof(DocumentViewModel.CursorColumn))
        {
            CursorPositionText.Text = string.Format(Strings.CursorPosition, doc.CursorLine, doc.CursorColumn);
        }
        else if (e.PropertyName == nameof(DocumentViewModel.ZoomLevel))
        {
            ZoomText.Text = ZoomLabel(doc);
        }
        else if (e.PropertyName is nameof(DocumentViewModel.Diagnostics) or nameof(DocumentViewModel.SpellingDiagnostics))
        {
            // The rows are rebuilt: keep each list's place, and the current problem's row.
            var offset = ProblemsScrollViewer?.Offset ?? default;
            var spellingOffset = SpellingScrollViewer?.Offset ?? default;
            Dispatcher.UIThread.Post(() =>
            {
                SyncProblemSelection(reveal: false); // the lists keep their place while typing
                SyncSpellingSelection(reveal: false);
                if (ProblemsScrollViewer is { } scroll && offset != default)
                    scroll.Offset = offset;
                if (SpellingScrollViewer is { } spellingScroll && spellingOffset != default)
                    spellingScroll.Offset = spellingOffset;
            }, DispatcherPriority.Loaded);
        }
    }

    private string ZoomLabel(DocumentViewModel doc)
        => _viewModel?.PreviewFitWidth == true ? Strings.ZoomFit : $"{doc.ZoomLevel}%";

    private void RebuildRecentFilesMenu(MainWindowViewModel vm)
    {
        foreach (var set in _menuSets)
            set.RecentFilesMenu.IsEnabled = vm.RecentFiles.Count > 0;
        foreach (var recent in _menuSets.Select(s => s.RecentFilesMenu.Items).Append(Tools.RecentItems))
        {
            recent.Clear();
            foreach (var path in vm.RecentFiles)
            {
                var item = new MenuItem { Header = path.Replace("_", "__") }; // "_" marks access keys in menu headers
                item.Click += (_, _) => vm.OpenRecentFileCommand.Execute(path);
                recent.Add(item);
            }
        }
    }

    /// <summary>A click on the app icon opens the window's system menu (Restore, Move, Size, Minimize,
    /// Maximize, Close) under it, as on any Windows window. The title bar is ours, and Avalonia keeps
    /// the system menu's own message (it gives Alt to the app's menus), so the menu is shown here.</summary>
    private void OnAppIconPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!OperatingSystem.IsWindows() || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || TryGetPlatformHandle()?.Handle is not { } hwnd) return;
        e.Handled = true;
        var at = AppIcon.PointToScreen(new Point(0, AppIcon.Bounds.Height + 4));
        Dispatcher.UIThread.Post(() => ShowSystemMenu(hwnd, at)); // out of the press: the menu runs its own loop
    }

    private void ShowSystemMenu(IntPtr hwnd, PixelPoint at)
    {
        const int ScSize = 0xF000, ScMove = 0xF010, ScMinimize = 0xF020, ScMaximize = 0xF030, ScRestore = 0xF120;
        const uint MfGrayed = 1, TpmReturnCmd = 0x0100, WmSysCommand = 0x0112;
        var menu = GetSystemMenu(hwnd, false);
        if (menu == IntPtr.Zero) return;
        // Windows greys what the window's state rules out; for a menu shown by hand, so must we.
        var maximized = WindowState == WindowState.Maximized;
        void Enable(int command, bool on) => EnableMenuItem(menu, (uint)command, on ? 0 : MfGrayed);
        Enable(ScRestore, maximized);
        Enable(ScMove, !maximized);
        Enable(ScSize, !maximized && CanResize);
        Enable(ScMinimize, true);
        Enable(ScMaximize, !maximized && CanResize);
        var command = TrackPopupMenu(menu, TpmReturnCmd, at.X, at.Y, 0, hwnd, IntPtr.Zero);
        if (command != 0) PostMessage(hwnd, WmSysCommand, command, 0);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool revert);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int EnableMenuItem(IntPtr menu, uint item, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, nint wParam, nint lParam);

    private void OnTitleDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            e.Handled = true;
            return;
        }

        BeginMoveDrag(e);
    }

    // Where the keyboard was when the palette opened.
    private IInputElement? _beforeOverlay;

    /// <summary>The command palette takes the keyboard in its search box as it opens,
    /// from its key, the menu or the palette, and gives it back as it closes, unless a command took it.</summary>
    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CommandPaletteViewModel.IsOpen) || _viewModel is null) return;
        var focused = FocusManager?.GetFocusedElement();
        var inOverlay = focused == CommandPaletteFilter;
        if (_viewModel.CommandPalette.IsOpen)
        {
            if (!inOverlay) _beforeOverlay = focused;
            Dispatcher.UIThread.Post(() => CommandPaletteFilter.Focus(), DispatcherPriority.Input);
        }
        else
        {
            var back = _beforeOverlay;
            _beforeOverlay = null;
            if (inOverlay || focused is null or Visual { IsEffectivelyVisible: false })
            {
                if (back is InputElement { IsEffectivelyVisible: true } was && was.GetVisualRoot() == this) was.Focus();
                else FocusDocument();
            }
        }
    }

    // --- Windows kept open beside this one: the syntax reference and the keyboard shortcuts ---

    private readonly Dictionary<Type, Window> _tools = [];
    private readonly Dictionary<Type, PixelPoint> _toolPlaces = []; // where each was left, for this session

    /// <summary>Shows the tool window of type <typeparamref name="T"/>, made by <paramref name="make"/> unless
    /// it is open already, where it was last left; it stays above this window and closes with it.</summary>
    private T ShowTool<T>(Func<T> make, Action? closed = null) where T : Window
    {
        if (_tools.TryGetValue(typeof(T), out var open))
        {
            open.Activate();
            return (T)open;
        }
        var tool = make();
        if (_toolPlaces.TryGetValue(typeof(T), out var at))
        {
            tool.WindowStartupLocation = WindowStartupLocation.Manual;
            tool.Position = at;
        }
        var hadKeyboard = false;
        tool.Closing += (_, _) =>
        {
            _toolPlaces[typeof(T)] = tool.Position;
            hadKeyboard = tool.IsActive;
        };
        tool.Closed += (_, _) =>
        {
            _tools.Remove(typeof(T));
            closed?.Invoke();
            if (hadKeyboard) Activate(); // the keyboard comes back here, as Windows does but not every Linux desktop
        };
        _tools[typeof(T)] = tool;
        tool.Show(this);
        return tool;
    }

    /// <summary>Undo or redo as the keys do: in the box of source open on the page, with its own history, else
    /// in the tab's source, whose history holds the page's changes too. Not in Read view, which edits nothing.</summary>
    private void OnUndoRequested(bool redo)
    {
        if (_viewModel is not { } vm || vm.IsReadMode) return;
        if (!vm.SourceBoxOpen) vm.FlushPendingEdits?.Invoke(); // what was just typed on the page is a change to take back
        var editor = vm.SourceBoxOpen
            ? FindDescendant<PreviewView>(PreviewPane)?.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault(e => !e.IsReadOnly)
            : FindDescendant<SourceEditorView>(EditorPane) is { } source && source.DataContext == vm.SelectedDocument ? source.Editor : null;
        if (redo) editor?.Redo();
        else editor?.Undo();
        if (vm is { InPlaceEditOpen: true, SourceBoxOpen: false }) vm.RequestRender(immediate: true); // the text is open in it: no pause
    }

    private void ShowKeyboardShortcuts()
    {
        if (_viewModel is { } vm) ShowTool(() => new KeyboardShortcutsWindow(vm.KeyboardShortcuts));
    }

    private void OnSyntaxReferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SyntaxReferenceViewModel.IsOpen) || _viewModel is null) return;
        if (_viewModel.SyntaxReference.IsOpen) ShowSyntaxReference();
        else _tools.GetValueOrDefault(typeof(SyntaxReferenceWindow))?.Close();
    }

    private void ShowSyntaxReference()
    {
        if (_viewModel is not { } vm) return;
        ShowTool(() =>
        {
            var reference = new SyntaxReferenceWindow { DataContext = vm.SyntaxReference };
            reference.Insert += InsertSyntax;
            return reference;
        }, closed: vm.SyntaxReference.Close).FocusSearch();
    }

    // --- Keyboard shortcuts ---

    /// <summary>Bold, italic, inline code and link, as the toolbar's tooltips say, in the source or an open block.</summary>
    private void OnFormatKey(object? sender, KeyEventArgs e)
    {
        if (Toolbar.FormatFor(e) is { } format
            && format is not (FormatCommand.Heading1 or FormatCommand.Heading2 or FormatCommand.Heading3) // the headings' own handling
            && (e.Source as Visual)?.FindAncestorOfType<TextEditor>(includeSelf: true) is { } editor
            && CompletionController.For(editor) is { } assist)
        {
            assist.Format(format);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_viewModel is null || e.Handled) return;

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && shift && e.Key == Key.Tab)
        {
            _viewModel.PreviousTabCommand.Execute(null);
            e.Handled = true;
        }
        else if (ctrl && !shift && e.Key == Key.Tab)
        {
            _viewModel.NextTabCommand.Execute(null);
            e.Handled = true;
        }
        // Ctrl alone: AltGr (Ctrl+Alt) with a digit types a character on many layouts.
        else if (CommandKey.AsWritten(e.KeyModifiers) == KeyModifiers.Control && ViewForKey(e.Key) is { } view)
        {
            _viewModel.SetEditorModeCommand.Execute(view);
            e.Handled = true;
        }
        // Heading levels in the editor with the keyboard: Ctrl+Shift+1 to 6, and 0 for a plain line.
        else if (CommandKey.AsWritten(e.KeyModifiers) == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key is >= Key.D0 and <= Key.D6
                 && (FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<TextEditor>(includeSelf: true) is { } editor
                 && CompletionController.For(editor) is { } assist)
        {
            assist.Heading(e.Key - Key.D0);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _viewModel.CommandPalette.IsOpen)
        {
            _viewModel.CommandPalette.Close();
            e.Handled = true;
        }
        // Redo with Ctrl+Shift+Z in an editor too, as on the page; the editors know only Ctrl+Y.
        else if (CommandKey.AsWritten(e.KeyModifiers) == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z
                 && (FocusManager?.GetFocusedElement() as Visual)?.FindAncestorOfType<TextEditor>(includeSelf: true) is { } focusedEditor)
        {
            focusedEditor.Redo();
            e.Handled = true;
        }
        // The page's changes are in the source's history, also while the source is hidden.
        // Not under an open block, whose own editor has its own history.
        else if (CommandKey.AsWritten(e.KeyModifiers) is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift) && e.Key is Key.Z or Key.Y
                 && PreviewPane.IsKeyboardFocusWithin && !_viewModel.InPlaceEditOpen && !_viewModel.IsReadMode
                 && FindDescendant<SourceEditorView>(EditorPane) is { } sourceView && sourceView.DataContext == _viewModel.SelectedDocument
                 && sourceView.Editor is { } source)
        {
            if (e.Key == Key.Y || shift) source.Redo(); else source.Undo();
            e.Handled = true;
        }
        // F6 moves between the source and the page.
        else if (e.Key == Key.F6 && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            SwitchPane(Regions.FirstOrDefault(r => r.IsKeyboardFocusWithin), e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
            e.Handled = true;
        }
        // The rest of the menus' keys. A menu item's InputGesture only shows its key; both
        // menu sets show the same ones, so the hamburger's set is the one looked up.
        else if ((e.KeyModifiers != KeyModifiers.None || e.Key is >= Key.F1 and <= Key.F24) && !CommandKey.TypesWithAltGr(e)
                 && MenuCommandFor(e) is { } item)
        {
            if (item.Command is { } command && command.CanExecute(item.CommandParameter)) command.Execute(item.CommandParameter);
            e.Handled = true;
        }
    }

    private MenuItem? MenuCommandFor(KeyEventArgs e)
    {
        _menuGestures ??= [.. HamburgerMenuItem.GetLogicalDescendants().OfType<MenuItem>()
            .Where(i => i.InputGesture is not null)
            .Select(i => (i.InputGesture!, i))];
        foreach (var (gesture, item) in _menuGestures)
            if (gesture.Matches(e))
                return item;
        return null;
    }

    /// <summary>A document on the page takes the keyboard when nothing that reads keys has it
    /// (nothing, the window, a clicked button or a hidden control), so its keys show and work at once.</summary>
    private void GiveThePageAnIdleKeyboard()
    {
        if (_viewModel is { EditorMode: EditorMode.Wysiwyg or EditorMode.Read, SelectedDocument: not null }
            && FocusManager?.GetFocusedElement() is null or TopLevel or Button or Visual { IsEffectivelyVisible: false })
            FindDescendant<PreviewView>(PreviewPane)?.FocusPage(outline: false);
    }

    /// <summary>The views in the order Ctrl+1 to 4 switch to them, as the toolbar and the View menu list them.</summary>
    private static readonly EditorMode[] ViewKeys = [EditorMode.Read, EditorMode.Wysiwyg, EditorMode.Split, EditorMode.Source];

    private static EditorMode? ViewForKey(Key key) => key switch
    {
        >= Key.D1 and <= Key.D4 => ViewKeys[key - Key.D1],
        >= Key.NumPad1 and <= Key.NumPad4 => ViewKeys[key - Key.NumPad1],
        _ => null,
    };

    /// <summary>Insert a reference entry's snippet at the source editor's caret (Source/Split), and give
    /// this window the keyboard to go on typing; the reference stays open. In WYSIWYG and Read, where
    /// there is no caret to target, the reference stays a lookup tool.</summary>
    private void InsertSyntax(AssistItem item)
    {
        if (_viewModel is null) return;
        var editorView = FindDescendant<SourceEditorView>(EditorPane);
        if (editorView is null || !EditorPane.IsVisible) // WYSIWYG and Read keep it hidden: no caret to see
        {
            _viewModel.StatusText = Strings.StatusSwitchModeToInsert;
            return;
        }

        editorView.InsertAtCaret(Ascolotl.Core.Editing.Assist.Snippet.Parse(item.Snippet).Text);
        Activate();
    }

    // --- Zoom gestures ---

    // Smooth zoom: 10 % per wheel notch, proportionally less for a touchpad's
    // fractional deltas (Windows sends a pinch as Ctrl+wheel).
    private void OnZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_viewModel is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        e.Handled = true;
        _viewModel.ZoomBy(Math.Pow(1.1, e.Delta.Y));
    }

    // macOS pinch: Delta.X is the relative magnification change.
    private void OnZoomMagnify(object? sender, PointerDeltaEventArgs e)
    {
        if (_viewModel is null) return;
        e.Handled = true;
        _viewModel.ZoomBy(1 + e.Delta.X);
    }

    // --- Command palette keyboard routing ---

    private void OnCommandPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel is null) return;

        if (e.Key == Key.Enter)
        {
            _viewModel.CommandPalette.ExecuteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _viewModel.CommandPalette.Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _viewModel.CommandPalette.MoveUp();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            _viewModel.CommandPalette.MoveDown();
            e.Handled = true;
        }
    }

    private void OnCommandPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        _viewModel?.CommandPalette.Close();
        e.Handled = true;
    }

    // --- DragDrop ---

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(DataFormat.File)) e.DragEffects = DragDropEffects.Copy;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is null || e.DataTransfer.TryGetFiles() is not { } files) return;

        var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Where(PastedImage.IsImage).ToList() is { Count: > 0 } images)
            await DropImages(images, e);

        foreach (var path in paths)
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".adoc" or ".asciidoc" or ".txt" or ".asc" || MarkdownFile.Is(path) || ImportFormatExtensions.OpensConverted(path))
            {
                await _viewModel.OpenFileByPathAsync(path);
            }
        }
    }

    /// <summary>Images dropped on a text go where they were dropped; on the page, after the block above.</summary>
    private async Task DropImages(IReadOnlyList<string> images, DragEventArgs e)
    {
        var over = this.InputHitTest(e.GetPosition(this)) as Visual;
        if (over?.FindAncestorOfType<TextEditor>(includeSelf: true) is { } editor)
        {
            if (CompletionController.For(editor) is not { } assist) return;
            var at = editor.GetPositionFromPoint(e.GetPosition(editor)) is { } place
                ? editor.Document.GetOffset(place.Location) : editor.Document.TextLength; // below the last line
            await assist.InsertImages(images, at);
        }
        else if (over?.FindAncestorOfType<PreviewView>(includeSelf: true) is { } page)
            await page.DropImages(images, e);
    }

    // --- Tab middle-click ---

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return; // Ctrl+wheel zooms
        var delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
        TabScroll.Offset = TabScroll.Offset.WithX(TabScroll.Offset.X - delta * 60);
        e.Handled = true;
    }

    private void OnAllTabsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_viewModel is not { } vm)
            return;

        Avalonia.Media.IBrush? Brush(string key) =>
            this.TryFindResource(key, ActualThemeVariant, out var v) ? v as Avalonia.Media.IBrush : null;

        var flyout = new MenuFlyout();
        foreach (var doc in vm.Documents)
        {
            var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(new TextBlock { Text = doc.TabTitle, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            // The tab's dot travels with its title, so a tab in the overflow still reports.
            if (doc.HasErrors || doc.HasWarnings)
            {
                header.Children.Add(new Avalonia.Controls.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Fill = Brush(doc.HasErrors ? "ForgeErrorBrush" : "ForgeWarningBrush"),
                });
            }
            var item = new MenuItem
            {
                Header = header,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = doc == vm.SelectedDocument,
            };
            ToolTip.SetTip(item, doc.FilePath ?? Strings.TabNotSavedYet);
            // The dot is visual only: the name says what it marks.
            var severity = doc.HasErrors ? Strings.SeverityError : doc.HasWarnings ? Strings.SeverityWarning : null;
            Avalonia.Automation.AutomationProperties.SetName(item,
                severity is null ? doc.TabTitle : $"{doc.TabTitle}, {severity}");
            item.Click += (_, _) => vm.SelectedDocument = doc;
            flyout.Items.Add(item);
        }
        flyout.ShowAt(AllTabsButton);
    }

    private void OnTabStripPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null) return;

        var point = e.GetCurrentPoint(DocumentTabStrip);
        if (!point.Properties.IsMiddleButtonPressed) return;

        // Find which tab item was clicked
        var source = e.Source as Visual;
        while (source is not null && source != DocumentTabStrip)
        {
            if (source.DataContext is DocumentViewModel doc)
            {
                _viewModel.CloseDocumentCommand.Execute(doc);
                e.Handled = true;
                return;
            }
            source = source.GetVisualParent();
        }
    }

    // --- Outline navigation ---

    private void OnOutlineItemTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is not null && (e.Source as StyledElement)?.DataContext is OutlineItem item)
            _viewModel.NavigateToOutlineItemCommand.Execute(item);
    }

    private void OnProblemItemPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || !e.GetCurrentPoint(ProblemsList).Properties.IsLeftButtonPressed
            || (e.Source as StyledElement)?.DataContext is not DocumentDiagnostic problem
            || (e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return; // its buttons do their own thing
        SetSpellingInFront(false); // F8 follows the list the user is acting on, focused or not
        _viewModel.ToggleProblemCommand.Execute(problem);
        e.Handled = true; // the selection follows the problem; the list does not take the keyboard from where it went
    }

    private void OnSpellingItemTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel is not null && (e.Source as StyledElement)?.DataContext is DocumentDiagnostic misspelling)
            _viewModel.NavigateToSpellingCommand.Execute(misspelling);
    }

    private void SetSpellingInFront(bool spelling)
    {
        if (_viewModel is not null) _viewModel.SpellingInFront = spelling;
    }

    // A heading of the outline goes to the top; a place in the text (a problem, a misspelling, a search hit), to the middle, where the eye looks for it.
    private void OnNavigateToLine(int lineNumber) => ScrollTo(lineNumber, 1, middle: false);

    private void OnNavigateToLineColumn(int line, int column) => ScrollTo(line, column, middle: true);

    private void ScrollTo(int lineNumber, int column, bool middle)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_viewModel is null) return;
            // WYSIWYG hides the source pane, so move the page instead.
            if (_viewModel.EditorMode is EditorMode.Wysiwyg or EditorMode.Read && FindDescendant<PreviewView>(PreviewPane) is { } page)
            {
                page.ScrollToSourceLine(lineNumber, (_viewModel.SelectedDocument?.SourceText ?? "").AsSpan().Count('\n') + 1, middle);
                _viewModel.SelectedDocument?.PutCursorOnPage(lineNumber + 1, column);
                // The keyboard follows, as it does to the source: onto the line's block.
                Dispatcher.UIThread.Post(page.FocusPage, DispatcherPriority.Background);
            }
            else
                FindDescendant<SourceEditorView>(EditorPane)?.ScrollToLine(lineNumber, column);
        }, DispatcherPriority.Background);
    }

    /// <summary>Typing on the empty screen starts a new document, as it promises: the
    /// character becomes its first text, and the editor takes the keys from there.</summary>
    private void OnEmptyStateTextInput(object? sender, TextInputEventArgs e)
    {
        if (_viewModel is not { HasNoDocuments: true } vm || string.IsNullOrWhiteSpace(e.Text)
            || e.Text.Any(char.IsControl) || vm.CommandPalette.IsOpen
            || FocusManager?.GetFocusedElement() is { } focused && IsTextEntry(focused))
            return;

        _typedSeed = e.Text;
        e.Handled = true;
        // Reading is for a document already written; typing starts writing one.
        if (vm.EditorMode == EditorMode.Read) vm.EditorMode = EditorMode.Wysiwyg;
        vm.NewDocumentCommand.Execute(null);
    }

    /// <summary>A field that takes text itself: the command palette, the project filter, an editor.</summary>
    private static bool IsTextEntry(IInputElement focused) =>
        focused is TextBox or AvaloniaEdit.TextEditor
        || (focused as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null
        || (focused as Visual)?.FindAncestorOfType<AvaloniaEdit.TextEditor>(includeSelf: true) is not null;
    private PreferencesDialog? _preferences;

    private void OnPreferencesRequested()
    {
        if (_viewModel is null) return;
        if (_preferences is { } open)
        {
            open.Activate();
            return;
        }
        var dialog = new PreferencesDialog(_viewModel);
        _preferences = dialog;
        dialog.Closed += (_, _) => _preferences = null;
        _ = dialog.ShowDialog(this);
    }

    private void OnFindInFilesRequested()
    {
        if (_viewModel is null) return;
        if (_viewModel.ProjectFolderPath is not { } folder)
        {
            _viewModel.StatusText = Strings.NoProjectForSearch;
            return;
        }
        var dialog = new FindInFilesDialog(folder);
        dialog.Closed += async (_, _) =>
        {
            if (dialog.Result is { } hit)
                await _viewModel.OpenAtLineAsync(hit.Path, hit.Line, hit.Column);
        };
        _ = dialog.ShowDialog(this);
    }

    private bool _listingQuickOpen;

    private async void OnQuickOpenRequested()
    {
        if (_viewModel is null) return;
        if (_viewModel.ProjectFolderPath is not { } folder)
        {
            _viewModel.StatusText = Strings.NoProjectForSearch;
            return;
        }
        if (_listingQuickOpen) return;
        _listingQuickOpen = true;
        List<QuickFile> files;
        try
        {
            files = await Task.Run(() => QuickOpenDialog.FilesIn(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _viewModel.StatusText = string.Format(Strings.StatusCouldNotReadFolder, ex.Message);
            return;
        }
        finally
        {
            _listingQuickOpen = false;
        }
        var dialog = new QuickOpenDialog(files);
        dialog.Closed += async (_, _) =>
        {
            if (dialog.Result is { } path)
                await _viewModel.OpenFileByPathAsync(path);
        };
        _ = dialog.ShowDialog(this);
    }

    private void OnGoToLineRequested()
    {
        if (_viewModel?.SelectedDocument is not { } doc) return;
        var source = FindDescendant<SourceEditorView>(EditorPane);
        // WYSIWYG and Read show no source pane: the document itself gives the line count.
        var lineCount = source?.Editor.Document.LineCount ?? CountLines(doc.SourceText);
        var dialog = new GoToLineDialog(doc.CursorLine, lineCount);
        dialog.Closed += (_, _) =>
        {
            if (dialog.Result is { } place) ScrollTo(place.Line - 1, place.Column, middle: true);
        };
        _ = dialog.ShowDialog(this);
    }

    private static int CountLines(string? text) =>
        string.IsNullOrEmpty(text) ? 1 : text.AsSpan().Count('\n') + 1;

    // After a new document is created, give it focus so the first keystroke
    // lands in it: the editor pane for Source/Split, or a fresh editable
    // paragraph block in the WYSIWYG preview. Text typed on the empty screen
    // seeds the document, and the caret goes after it.
    private void OnNewDocumentCreated()
    {
        if (_viewModel is null) return;

        var typed = _typedSeed;
        _typedSeed = null;

        if (_viewModel.EditorMode == EditorMode.Wysiwyg)
        {
            Dispatcher.UIThread.Post(
                () => FindDescendant<PreviewView>(PreviewPane)?.StartFreshParagraphEdit(typed),
                DispatcherPriority.Background);
            return;
        }

        if (typed is { } seed && _viewModel.SelectedDocument is { } doc)
            doc.SourceText = seed;

        // Source / Split: the new document's editor view is created
        // asynchronously, so a Background post fires too early (the editor isn't
        // wired up yet, especially for the first doc from the empty state).
        // Defer to HookEditorScroll, which runs once the editor pane is ready.
        _pendingNewDocCaret = typed?.Length ?? 0;
        _pendingNewDocFocus = true;
    }

    // --- Scroll synchronization ---

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (!_editorPaneHooked)
        {
            EditorPane.PropertyChanged += OnEditorPanePropertyChanged;
            _editorPaneHooked = true;
        }
        Dispatcher.UIThread.Post(HookEditorScroll, DispatcherPriority.Loaded);
        Dispatcher.UIThread.Post(GiveThePageAnIdleKeyboard, DispatcherPriority.Background); // a restored session
    }

    private void OnEditorPanePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == ContentControl.ContentProperty)
            Dispatcher.UIThread.Post(HookEditorScroll, DispatcherPriority.Loaded);
    }

    private void HookEditorScroll()
    {
        // Unhook previous
        if (_editorScrollViewer is not null)
        {
            _editorScrollViewer.ScrollChanged -= OnEditorScrollChanged;
            _editorScrollViewer = null;
        }
        if (_cachedPreviewView is not null)
        {
            _cachedPreviewView.SourceLineRequested -= OnPreviewSourceLineRequested;
            _cachedPreviewView.SourceLineClicked -= OnPreviewSourceLineClicked;
        }

        var editorView = FindDescendant<SourceEditorView>(EditorPane);
        if (editorView is null) return;

        _cachedTextEditor = editorView.FindControl<AvaloniaEdit.TextEditor>("Editor");
        if (_cachedTextEditor is null) return;

        // Focus a freshly created document's editor for the first keystroke
        // (queued by OnNewDocumentCreated). Defer one more pass so the TextArea
        // is fully loaded before it takes keyboard focus.
        if (_pendingNewDocFocus)
        {
            _pendingNewDocFocus = false;
            var ev = editorView;
            var caret = _pendingNewDocCaret;
            _pendingNewDocCaret = 0;
            Dispatcher.UIThread.Post(() => ev.FocusEditor(caret), DispatcherPriority.Input);
        }

        _editorScrollViewer = FindDescendant<ScrollViewer>(_cachedTextEditor);
        if (_editorScrollViewer is not null)
            _editorScrollViewer.ScrollChanged += OnEditorScrollChanged;

        _cachedPreviewView = FindDescendant<PreviewView>(PreviewPane);
        if (_cachedPreviewView is not null)
        {
            _cachedPreviewView.SourceLineRequested += OnPreviewSourceLineRequested;
            _cachedPreviewView.SourceLineClicked += OnPreviewSourceLineClicked;
        }
    }

    /// <summary>
    /// Click-to-source: user clicked rendered preview content resolving to
    /// editor (<paramref name="line"/>, <paramref name="column"/>) — exact
    /// when 1.0.9 inline source ranges resolved the click, line-only
    /// (column 0) on the line-map fallback. Scroll the editor so that source
    /// line's top edge lands at the click's viewport-Y, so the clicked line
    /// sits visually across from where it is in the preview, and place the
    /// caret at the resolved column. Focus stays put (the user is in the
    /// preview).
    /// </summary>
    private void OnPreviewSourceLineClicked(int line, int column, double clickViewportY)
    {
        if (_viewModel is null || _viewModel.EditorMode != EditorMode.Split)
            return;
        if (_cachedTextEditor is null || _editorScrollViewer is null)
            return;

        var doc = _cachedTextEditor.Document;
        if (doc is null || doc.LineCount <= 0) return;

        var textView = _cachedTextEditor.TextArea.TextView;
        var lineHeight = textView.DefaultLineHeight;
        var wordWrap = _cachedTextEditor.WordWrap;
        var maxLine = doc.LineCount - 1;
        var clampedLine = Math.Clamp(line, 0, maxLine);

        double lineContentY;
        if (wordWrap)
        {
            var dl = doc.GetLineByNumber(clampedLine + 1);
            lineContentY = textView.GetVisualTopByDocumentLine(dl.LineNumber);
        }
        else
        {
            lineContentY = clampedLine * lineHeight;
        }

        var max = Math.Max(0, _editorScrollViewer.Extent.Height - _editorScrollViewer.Viewport.Height);
        var targetY = Math.Clamp(lineContentY - clickViewportY, 0, max);

        _syncingScroll = true;
        if (_cachedPreviewView is not null) _cachedPreviewView.SuppressReverseSync = true;
        try
        {
            _editorScrollViewer.Offset = new Vector(_editorScrollViewer.Offset.X, targetY);

            // Place the caret at the resolved column, clamped to the line's
            // length. column<=0 (line-map fallback) lands at the line start.
            var docLine = doc.GetLineByNumber(clampedLine + 1);
            var caretOffset = docLine.Offset + Math.Clamp(column, 0, docLine.Length);
            _cachedTextEditor.CaretOffset = caretOffset;
            FindDescendant<SourceEditorView>(EditorPane)?.TakeCursor();
        }
        finally
        {
            ClearSyncFlagsAfterLayout();
        }
    }

    /// <summary>
    /// Reverse sync: the preview was scrolled or clicked, requesting the
    /// editor's caret/scroll to move to <paramref name="line"/>. Scrolls the
    /// editor's first visible line to match, using visual line positions
    /// when word-wrap is on so wrapped paragraphs land at the right pixel.
    /// </summary>
    private void OnPreviewSourceLineRequested(int line, double fraction)
    {
        if (_syncingScroll || _viewModel is null || !_viewModel.SyncScrolling)
            return;
        if (_viewModel.EditorMode != EditorMode.Split) return;
        if (_cachedTextEditor is null || _editorScrollViewer is null) return;

        var doc = _cachedTextEditor.Document;
        if (doc is null || doc.LineCount <= 0) return;

        var textArea = _cachedTextEditor.TextArea;
        var textView = textArea.TextView;
        var wordWrap = _cachedTextEditor.WordWrap;
        var lineHeight = textView.DefaultLineHeight;
        var clampedLine = Math.Clamp(line, 0, doc.LineCount - 1);

        double targetY;
        if (wordWrap)
        {
            // 1-based line number for AvaloniaEdit; first visible row for the
            // requested document line, plus the sub-line fraction times the
            // line height. Visual top is in document content space.
            var docLine = doc.GetLineByNumber(clampedLine + 1);
            targetY = textView.GetVisualTopByDocumentLine(docLine.LineNumber)
                      + Math.Clamp(fraction, 0.0, 1.0) * lineHeight;
        }
        else
        {
            targetY = (clampedLine + Math.Clamp(fraction, 0.0, 1.0)) * lineHeight;
        }

        // Clamp into the editor's valid scroll range.
        var max = Math.Max(0, _editorScrollViewer.Extent.Height - _editorScrollViewer.Viewport.Height);
        targetY = Math.Clamp(targetY, 0, max);

        // While we drive the editor, suppress both sides so the
        // ScrollChanged events the assignment triggers don't bounce back
        // and start a feedback loop. The reset has to wait until AFTER the
        // resulting layout pass fires its ScrollChanged — clearing
        // synchronously in `finally` happens before those events fire and
        // breaks the suppression.
        _syncingScroll = true;
        if (_cachedPreviewView is not null) _cachedPreviewView.SuppressReverseSync = true;
        _editorScrollViewer.Offset = new Vector(_editorScrollViewer.Offset.X, targetY);
        ClearSyncFlagsAfterLayout();
    }

    /// <summary>
    /// Posts a low-priority callback that clears the cross-pane sync flags
    /// after the next layout / ScrollChanged round has fired. Single source
    /// of truth for closing a sync transaction in either direction.
    /// </summary>
    private void ClearSyncFlagsAfterLayout()
    {
        Dispatcher.UIThread.Post(() =>
        {
            _syncingScroll = false;
            if (_cachedPreviewView is not null)
                _cachedPreviewView.SuppressReverseSync = false;
        }, DispatcherPriority.Background);
    }

    private void OnEditorScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_syncingScroll || _viewModel is null || !_viewModel.SyncScrolling)
            return;
        if (_viewModel.EditorMode != EditorMode.Split)
            return;
        // The source grown by what is typed on the page: nobody scrolled, the page stays.
        if (PreviewPane.IsKeyboardFocusWithin && Math.Abs(e.OffsetDelta.Y) < 0.5)
            return;

        var sv = sender as ScrollViewer;
        if (sv is null || _cachedTextEditor is null) return;

        var doc = _cachedTextEditor.Document;
        if (doc is null || doc.LineCount <= 0) return;

        var textArea = _cachedTextEditor.TextArea;
        var textView = textArea.TextView;
        var wordWrap = _cachedTextEditor.WordWrap;
        var lineHeight = textView.DefaultLineHeight;
        var totalLines = doc.LineCount;

        (int Line, double Fraction) first;
        if (wordWrap && textView.VisualLinesValid && textView.VisualLines.Count > 0)
        {
            var docLine = textView.GetDocumentLineByVisualTop(sv.Offset.Y);
            if (docLine is null)
            {
                first = (0, 0);
            }
            else
            {
                var lineNumber = docLine.LineNumber;
                var top = textView.GetVisualTopByDocumentLine(lineNumber);
                var next = lineNumber < totalLines ? textView.GetVisualTopByDocumentLine(lineNumber + 1) : top + lineHeight;
                first = ScrollSyncCalculator.GetFirstVisibleWrappedLine(sv.Offset.Y, lineNumber, top, next, totalLines);
            }
        }
        else
        {
            first = ScrollSyncCalculator.GetFirstVisibleLine(sv.Offset.Y, lineHeight, totalLines);
        }

        var (line, frac) = first;

        _syncingScroll = true;
        // Also suppress reverse sync while we drive the preview — the
        // preview's resulting ScrollChanged fires AFTER this handler returns
        // (next layout pass). Hold both flags until that pass has settled
        // via ClearSyncFlagsAfterLayout below.
        if (_cachedPreviewView is not null) _cachedPreviewView.SuppressReverseSync = true;
        try
        {
            // The source stops at its last line, so over its last screen the
            // preview eases to its own end; once there it stays while the
            // source scrolls on (pulling the source back made it jump).
            var toEnd = ScrollSyncCalculator.EaseToEnd(
                sv.Offset.Y, sv.Extent.Height - sv.Viewport.Height, sv.Viewport.Height);
            _cachedPreviewView?.SyncToSourceLine(line, frac, totalLines, toEnd);
        }
        finally
        {
            ClearSyncFlagsAfterLayout();
        }
    }

    private static T? FindDescendant<T>(Visual visual) where T : Visual
    {
        foreach (var child in visual.GetVisualChildren())
        {
            if (child is T match) return match;
            var found = FindDescendant<T>(child);
            if (found is not null) return found;
        }
        return null;
    }
}
