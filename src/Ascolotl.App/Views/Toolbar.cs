using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using static Ascolotl.Core.Editing.FormatCommand;

namespace Ascolotl.App.Views;

/// <summary>
/// The toolbar's tools, in one row that folds from its end into » when the window is narrow:
/// New, Open (with the recent files) and Save; Undo and Redo; the Style, Import and Export menus;
/// then, in the views that format (<see cref="FormattingShown"/>), the formatting tools; at the right end, the view's toggles: Show Title &amp; TOC, Page Preview,
/// Fit Width and Sync Scrolling where they apply, and the Outline. The buttons never take the keyboard, so the editor keeps its selection and an open in-place edit
/// stays open; the window decides which editor <see cref="FormatRequested"/> applies to.
/// </summary>
public sealed class Toolbar : Border
{
    public static readonly StyledProperty<bool> MarkdownProperty =
        AvaloniaProperty.Register<Toolbar, bool>(nameof(Markdown));

    /// <summary>Hides the commands Markdown doesn't have.</summary>
    public bool Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public static readonly StyledProperty<bool> FormattingShownProperty =
        AvaloniaProperty.Register<Toolbar, bool>(nameof(FormattingShown));

    /// <summary>The view formats (Split, WYSIWYG): show the formatting tools.</summary>
    public bool FormattingShown
    {
        get => GetValue(FormattingShownProperty);
        set => SetValue(FormattingShownProperty, value);
    }

    public event Action<FormatCommand>? FormatRequested;

    public static readonly StyledProperty<bool> EditOpenProperty =
        AvaloniaProperty.Register<Toolbar, bool>(nameof(EditOpen));

    /// <summary>An in-place edit is open: show its Apply and Cancel.</summary>
    public bool EditOpen
    {
        get => GetValue(EditOpenProperty);
        set => SetValue(EditOpenProperty, value);
    }

    /// <summary>Apply (true) or Cancel (false) pressed.</summary>
    public event Action<bool>? EditActionRequested;

    public static readonly StyledProperty<bool> InTableProperty =
        AvaloniaProperty.Register<Toolbar, bool>(nameof(InTable));

    /// <summary>The caret is in a table: show the row and column tools.</summary>
    public bool InTable
    {
        get => GetValue(InTableProperty);
        set => SetValue(InTableProperty, value);
    }

    public event Action<TableOp>? TableRequested;

    /// <summary>A new table, of so many rows and columns.</summary>
    public event Action<int, int>? NewTableRequested;

    /// <summary>The toolbar's own copy of the application menus: its Style, Import and Export buttons open theirs.</summary>
    public AppMenus Menus { get; } = new();

    /// <summary>The recent files, under the arrow beside Open; the window fills it.</summary>
    public ItemCollection RecentItems => _recent.Items;

    /// <summary>The Export menu, under the arrow beside Export; the window adds the export profiles to it.</summary>
    public ItemCollection ExportItems => _export.Items;

    private readonly ToolbarStrip _strip;
    private readonly StackPanel _editActions;
    private readonly StackPanel _tableTools;
    private readonly List<StackPanel> _formatGroups = [];
    private readonly Dictionary<FormatCommand, Button> _buttons = [];
    private readonly MenuFlyout _recent = new();
    private readonly MenuFlyout _style = new();
    private readonly MenuFlyout _import = new();
    private readonly MenuFlyout _export = new();
    private readonly Button _new, _open, _recentArrow, _save, _undo, _redo, _exportPdf;
    private readonly ToggleButton _titleToc, _pagePreview, _fitWidth, _syncScrolling, _outline;
    private MainWindowViewModel? _vm;

    // Outline icons on a 24-unit grid, drawn at 16 px.
    private const string NewIcon = "M13.5 3.5 H6.5 A1 1 0 0 0 5.5 4.5 V19.5 A1 1 0 0 0 6.5 20.5 H17.5 A1 1 0 0 0 18.5 19.5 V8.5 Z M13.5 3.5 V8.5 H18.5 M12 11.5 V17.5 M9 14.5 H15";
    private const string OpenIcon = "M3.5 18.5 V6.5 A1 1 0 0 1 4.5 5.5 H9 L11 7.5 H18.5 A1 1 0 0 1 19.5 8.5 V10.5 M3.5 18.5 L6.5 11.5 H21.5 L18.5 18.5 Z";
    private const string SaveIcon = "M4.5 4.5 H16.5 L19.5 7.5 V19.5 H4.5 Z M8 4.5 V9 H15 V4.5 M7.5 19.5 V14 H16.5 V19.5";
    private const string UndoIcon = "M9 14.5 L4.5 10 L9 5.5 M4.5 10 H14.5 A5 5 0 0 1 14.5 20 H11";
    private const string RedoIcon = "M15 14.5 L19.5 10 L15 5.5 M19.5 10 H9.5 A5 5 0 0 0 9.5 20 H13";
    private const string StyleIcon = "M4 20 L9.5 5 H10.5 L16 20 M6.2 14.5 H13.8 M17 9 C17 6 21 6 21 9 V20 M21 12.5 C21 10 17 10 17 12.5 V14 C17 16.5 21 16.5 21 14";
    private const string ImportIcon = "M12 3.5 V14.5 M7.5 10 L12 14.5 L16.5 10 M4.5 14.5 V19.5 H19.5 V14.5";
    private const string ExportIcon = "M12 14.5 V3.5 M7.5 8 L12 3.5 L16.5 8 M4.5 14.5 V19.5 H19.5 V14.5";
    private const string ArrowIcon = "M8 10 L12 14 L16 10";
    private const string TitleTocIcon = "M4.5 5.5 H19.5 M4.5 9.5 H14 M7.5 13.5 H19.5 M7.5 17 H19.5 M7.5 20.5 H15";
    private const string PagePreviewIcon = "M5.5 3.5 H18.5 V10.5 H5.5 Z M5.5 13.5 H18.5 V20.5 H5.5 Z";
    private const string FitWidthIcon = "M3.5 5 V19 M20.5 5 V19 M7 12 H17 M9.5 9.5 L7 12 L9.5 14.5 M14.5 9.5 L17 12 L14.5 14.5";
    private const string SyncScrollingIcon = "M8 4 V20 M5 17 L8 20 L11 17 M16 4 V20 M13 17 L16 20 L19 17";
    private const string OutlineIcon = "M3.5 4.5 H20.5 V19.5 H3.5 Z M14.5 4.5 V19.5 M16.5 8.5 H18.5 M16.5 12 H18.5 M16.5 15.5 H18.5";

    private static readonly (TableOp Op, string Icon)[] TableTools =
    [
        (TableOp.RowAbove, "M3.5 12.5 H20.5 V19.5 H3.5 Z M3.5 16 H20.5 M12 3.5 V9.5 M9 6.5 H15"),
        (TableOp.RowBelow, "M3.5 4.5 H20.5 V11.5 H3.5 Z M3.5 8 H20.5 M12 14.5 V20.5 M9 17.5 H15"),
        (TableOp.ColumnLeft, "M11.5 3.5 H19.5 V20.5 H11.5 Z M15.5 3.5 V20.5 M6.5 9 V15 M3.5 12 H9.5"),
        (TableOp.ColumnRight, "M4.5 3.5 H12.5 V20.5 H4.5 Z M8.5 3.5 V20.5 M17.5 9 V15 M14.5 12 H20.5"),
        (TableOp.DeleteRow, "M3.5 5.5 H20.5 V12.5 H3.5 Z M8.5 17.5 H15.5"),
        (TableOp.DeleteColumn, "M4.5 3.5 H11.5 V20.5 H4.5 Z M15.5 12 H20.5"),
        (TableOp.AlignLeft, "M4.5 6 H19.5 M4.5 10 H13 M4.5 14 H19.5 M4.5 18 H13"),
        (TableOp.AlignCenter, "M4.5 6 H19.5 M8 10 H16 M4.5 14 H19.5 M8 18 H16"),
        (TableOp.AlignRight, "M4.5 6 H19.5 M11 10 H19.5 M4.5 14 H19.5 M11 18 H19.5"),
    ];

    private static readonly (FormatCommand Command, string Icon)[][] Groups =
    [
        [
            (Bold, "M7 5 H12.5 A3.5 3.5 0 0 1 12.5 12 H7 Z M7 12 H13.5 A3.5 3.5 0 0 1 13.5 19 H7 Z"),
            (Italic, "M10 5 H17 M7 19 H14 M13.5 5 L10.5 19"),
            (Code, "M8.5 7 L3.5 12 L8.5 17 M15.5 7 L20.5 12 L15.5 17"),
            (Link, "M10 14 L14 10 M8.5 11.5 L6.5 13.5 A3.5 3.5 0 0 0 11.5 18.5 L13.5 16.5 M10.5 7.5 L12.5 5.5 A3.5 3.5 0 0 1 17.5 10.5 L15.5 12.5"),
        ],
        [
            (Heading1, "M3.5 6 V18 M11.5 6 V18 M3.5 12 H11.5 M15.5 9.8 L18 8 V18"),
            (Heading2, "M3.5 6 V18 M11.5 6 V18 M3.5 12 H11.5 M15 10 C15 7.5 20.5 7.5 20.5 10.2 C20.5 12.8 15 14.5 15 18 H20.5"),
            (Heading3, "M3.5 6 V18 M11.5 6 V18 M3.5 12 H11.5 M15 8 H20.3 L17.3 11.8 C19.6 11.6 20.8 13 20.6 14.8 C20.4 17.8 16.4 18.6 15 17"),
        ],
        [
            (BulletedList, "M9.5 7 H20 M9.5 12 H20 M9.5 17 H20 M4 7 A1 1 0 1 0 6 7 A1 1 0 1 0 4 7 M4 12 A1 1 0 1 0 6 12 A1 1 0 1 0 4 12 M4 17 A1 1 0 1 0 6 17 A1 1 0 1 0 4 17"),
            (NumberedList, "M10 7 H20 M10 12 H20 M10 17.5 H20 M4 5.8 L5.6 4.8 V9.2 M3.8 11.2 C3.8 9.6 7 9.6 7 11.3 C7 12.6 3.8 13.4 3.8 14.4 H7 M3.8 15.6 H6.9 L5.2 17.4 C6.6 17.3 7.2 18.1 7 19 C6.8 20.4 4.6 20.6 3.8 19.8"),
            (Quote, "M5 5.5 V18.5 M9.5 7.5 H19 M9.5 12 H19 M9.5 16.5 H16"),
            (CodeBlock, "M3.5 4.5 H20.5 V19.5 H3.5 Z M10 9 L7.5 12 L10 15 M14 9 L16.5 12 L14 15"),
        ],
        [
            (FormatCommand.Image, "M3.5 4.5 H20.5 V19.5 H3.5 Z M3.5 16.5 L8.5 11.5 L13.5 16.5 M12 15 L15 12 L20.5 17.5 M15.5 8.5 A1 1 0 1 0 17.5 8.5 A1 1 0 1 0 15.5 8.5"),
            (Table, "M3.5 4.5 H20.5 V19.5 H3.5 Z M3.5 9.5 H20.5 M3.5 14.5 H20.5 M12 4.5 V19.5"),
            (Note, "M3 12 A9 9 0 1 1 21 12 A9 9 0 1 1 3 12 Z M12 11 V16.5 M12 7.5 L12 7.6"),
        ],
    ];

    public Toolbar()
    {
        _strip = new ToolbarStrip { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };

        // File, Edit, then the Style, Import and Export menus, as on the menu bar.
        _new = IconButton(NewIcon, Label(Strings.CommandNewDocument, "Ctrl+N"), Strings.CommandNewDocument);
        _open = IconButton(OpenIcon, Label(Strings.CommandOpenDocument, "Ctrl+O"), Strings.CommandOpenDocument);
        _recentArrow = ArrowButton(_recent, Plain(Strings.RecentFiles));
        _save = IconButton(SaveIcon, Label(Strings.CommandSave, "Ctrl+S"), Strings.CommandSave);
        _undo = IconButton(UndoIcon, Label(Strings.CommandUndo, "Ctrl+Z"), Strings.CommandUndo);
        _redo = IconButton(RedoIcon, Label(Strings.CommandRedo, "Ctrl+Y"), Strings.CommandRedo);
        _exportPdf = IconButton(ExportIcon, Label(Strings.CommandExportAsPDF, "Ctrl+E"), Strings.CommandExportAsPDF);
        _strip.Children.Add(Group(false, _new, _open, _recentArrow, _save));
        _strip.Children.Add(Group(true, _undo, _redo));
        _strip.Children.Add(Group(true,
            MenuButton(StyleIcon, _style, Plain(Strings.Style)),
            MenuButton(ImportIcon, _import, Plain(Strings.Import)),
            _exportPdf, ArrowButton(_export, Plain(Strings.Export))));

        // The menus' own items: their texts, checks, keys and states stay those of the menus.
        AppMenus.ShowPlatformKeys([Menus]);
        Take(Menus.StyleMenu, _style);
        Take(Menus.ImportMenu, _import);
        Take(Menus.ExportMenu, _export);

        foreach (var group in Groups)
        {
            var buttons = new List<Control>();
            foreach (var (command, icon) in group)
                buttons.Add(_buttons[command] = command == Table ? TableButton(icon) : FormatButton(command, icon, c => FormatRequested?.Invoke(c)));
            if (group == Groups[0]) buttons.Add(MoreButton(c => FormatRequested?.Invoke(c), () => Markdown));
            var formatGroup = Group(true, [.. buttons]);
            _formatGroups.Add(formatGroup);
            _strip.Children.Add(formatGroup);
        }
        var tableButtons = new List<Control>();
        foreach (var (op, icon) in TableTools)
        {
            var button = IconButton(icon, TableTooltip(op), TableTooltip(op));
            button.Click += (_, _) => TableRequested?.Invoke(op);
            tableButtons.Add(button);
        }
        _tableTools = Group(true, [.. tableButtons]);
        _strip.Children.Add(_tableTools);
        UpdateFormatting();

        var apply = EditAction(Strings.InlineApply, CommandKey.Text(Strings.InlineApplyTip)!, apply: true);
        apply.Classes.Add("apply");
        _editActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0),
            Spacing = 4,
            IsVisible = false,
            Children = { apply, EditAction(Strings.InlineCancel, Strings.InlineCancelTip, apply: false) },
        };
        DockPanel.SetDock(_editActions, Dock.Right);

        _titleToc = ViewToggle(TitleTocIcon, Plain(Strings.ShowTitleTOC));
        _pagePreview = ViewToggle(PagePreviewIcon, Plain(Strings.PagePreview));
        _fitWidth = ViewToggle(FitWidthIcon, Plain(Strings.FitWidth));
        _syncScrolling = ViewToggle(SyncScrollingIcon, Plain(Strings.SyncScrolling));
        _outline = ViewToggle(OutlineIcon, Plain(Strings.ToggleOutline));
        ToolTip.SetTip(_outline, Label(Plain(Strings.ToggleOutline), "Ctrl+Shift+L"));
        var viewTools = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _titleToc, _pagePreview, _fitWidth, _syncScrolling, _outline, Separator() },
        };
        DockPanel.SetDock(viewTools, Dock.Right);
        Child = new DockPanel { Children = { viewTools, _editActions, _strip } };
    }

    /// <summary>The groups now folded behind » for want of room.</summary>
    public IReadOnlyList<Control> Folded => _strip.Folded;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        var vm = DataContext as MainWindowViewModel;
        if (_vm is not null) _vm.PropertyChanged -= OnViewModelChanged;
        _vm = vm;
        if (vm is not null) vm.PropertyChanged += OnViewModelChanged;
        _titleToc.Command = vm?.ToggleShowTitleAndTocCommand;
        _pagePreview.Command = vm?.TogglePagePreviewCommand;
        _fitWidth.Command = vm?.TogglePreviewFitWidthCommand;
        _syncScrolling.Command = vm?.ToggleSyncScrollingCommand;
        _outline.Command = vm?.ToggleOutlinePaneCommand;
        UpdateViewTools();
        _new.Command = vm?.NewDocumentCommand;
        _open.Command = vm?.OpenDocumentCommand;
        _save.Command = vm?.SaveDocumentCommand;
        _undo.Command = vm?.UndoCommand;
        _redo.Command = vm?.RedoCommand;
        (_exportPdf.Command, _exportPdf.CommandParameter) = (vm?.ExportCommand, ExportFormat.Pdf);
        // A flyout's items join the tree only while it is open: give them the window's data now, so
        // their bindings hold while closed (» copies them from here).
        foreach (var item in _style.Items.Concat(_import.Items).Concat(_export.Items).OfType<Control>())
            item.DataContext = DataContext;
    }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateViewTools();

    /// <summary>Each toggle where it applies, lit when on, as the View menu's checks.</summary>
    private void UpdateViewTools()
    {
        var vm = _vm;
        _titleToc.IsChecked = vm?.ShowTitleAndToc == true;
        _pagePreview.IsChecked = vm?.PagePreview == true;
        _fitWidth.IsChecked = vm?.PreviewFitWidth == true;
        _syncScrolling.IsChecked = vm?.SyncScrolling == true;
        _outline.IsChecked = vm?.ShowOutlinePane == true;
        var previewed = vm is { IsSourceMode: false }; // Source shows no preview
        _titleToc.IsVisible = _pagePreview.IsVisible = previewed;
        _fitWidth.IsVisible = previewed && vm!.PagePreview;
        _syncScrolling.IsVisible = vm?.IsSplitMode == true;
    }

    private static void Take(MenuItem menu, MenuFlyout flyout)
    {
        foreach (var item in menu.Items.ToList())
        {
            menu.Items.Remove(item);
            flyout.Items.Add(item);
        }
    }

    private static string Plain(string menuText) => menuText.Replace("_", "").TrimEnd('.', '…');

    private static string Label(string name, string key) => $"{name} ({CommandKey.Text(key)})";

    private static StackPanel Group(bool separated, params Control[] tools)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (separated)
            group.Children.Add(Separator());
        group.Children.AddRange(tools);
        return group;
    }

    private Button EditAction(string label, string tip, bool apply)
    {
        var button = new Button { Classes = { "format-action" }, Focusable = false, Content = label };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => EditActionRequested?.Invoke(apply);
        return button;
    }

    private static Border Separator() =>
        new() { Classes = { "format-separator" }, Width = 1, Height = 14, Margin = new Thickness(6, 0) };

    private static Path Icon(string icon, double size = 16)
    {
        var geometry = Geometry.Parse(icon);
        geometry.Transform = new ScaleTransform(size / 24.0, size / 24.0);
        return new Path { Classes = { "icon" }, Data = geometry, Stretch = Stretch.None, Width = size, Height = size };
    }

    private static Button IconButton(string icon, string tip, string name)
    {
        var button = new Button { Classes = { "format" }, Focusable = false, Content = Icon(icon) };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>Asks for the new table's size; from the » menu, where there is nothing to open it under, a small one.</summary>
    private Button TableButton(string icon)
    {
        var sizes = TableSizePicker.Create((rows, columns) => NewTableRequested?.Invoke(rows, columns));
        var button = IconButton(icon, Tooltip(Table), Tooltip(Table));
        button.Click += (_, _) =>
        {
            if (Folded.Contains(button.Parent)) FormatRequested?.Invoke(Table);
            else sizes.ShowAt(button);
        };
        return button;
    }

    private static Button FormatButton(FormatCommand command, string icon, Action<FormatCommand> apply)
    {
        var button = IconButton(icon, Tooltip(command), Tooltip(command));
        button.Click += (_, _) => apply(command);
        if (KeyFor(command) is { } key)
        {
            ToolTip.SetTip(button, $"{Tooltip(command)} ({key.ToString("p", null)})"); // "p": as the menus show keys
            AutomationProperties.SetAcceleratorKey(button, key.ToString("p", null));
        }
        return button;
    }

    /// <summary>Bold, italic, code, link and the menu of more, for the bar over a selection on the page.</summary>
    public static IEnumerable<Button> TextButtons(Action<FormatCommand> apply, Func<bool> markdown) =>
        Groups[0].Select(b => FormatButton(b.Command, b.Icon, apply)).Append(MoreButton(apply, markdown));

    /// <summary>The looks of words that have no button of their own.</summary>
    public static readonly FormatCommand[] MoreLooks = [Strikethrough, Highlight, Superscript, Subscript, FormatCommand.Math, Clear];

    /// <summary>On the menu of <see cref="MoreButton"/>: opening it leaves the text on the page open.</summary>
    public const string LooksClass = "looks";

    private static Button MoreButton(Action<FormatCommand> apply, Func<bool> markdown)
    {
        var menu = new MenuFlyout { FlyoutPresenterClasses = { LooksClass } };
        foreach (var command in MoreLooks)
        {
            var item = new MenuItem { Header = Tooltip(command), InputGesture = KeyFor(command) };
            item.Click += (_, _) => apply(command);
            menu.Opening += (_, _) => item.IsVisible = TextFormatting.Supports(command, markdown());
            menu.Items.Add(item);
        }
        return ArrowButton(menu, Strings.FormatMore);
    }

    /// <summary>A view setting, on or off: the button shows which, to the eye and to a screen reader.</summary>
    private static ToggleButton ViewToggle(string icon, string name)
    {
        var button = new ToggleButton { Classes = { "format" }, Focusable = false, Content = Icon(icon) };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>An icon with a small arrow: a click opens its menu.</summary>
    private static Button MenuButton(string icon, MenuFlyout menu, string name)
    {
        var button = new Button
        {
            Classes = { "format", "menu" },
            Focusable = false,
            Flyout = menu,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { Icon(icon), Icon(ArrowIcon, 10) } },
        };
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    /// <summary>The narrow arrow beside a button, opening the menu of what else it can do.</summary>
    private static Button ArrowButton(MenuFlyout menu, string name)
    {
        var button = new Button { Classes = { "format", "arrow" }, Focusable = false, Flyout = menu, Content = Icon(ArrowIcon, 10) };
        // An empty menu has nothing to open: no recent files yet.
        menu.Items.CollectionChanged += (_, _) => button.IsEnabled = menu.Items.Count > 0;
        button.IsEnabled = menu.Items.Count > 0;
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static string TableTooltip(TableOp op) => op switch
    {
        TableOp.RowAbove => Strings.TableRowAbove,
        TableOp.RowBelow => Strings.TableRowBelow,
        TableOp.ColumnLeft => Strings.TableColumnLeft,
        TableOp.ColumnRight => Strings.TableColumnRight,
        TableOp.DeleteRow => Strings.MenuDeleteRow,
        TableOp.AlignLeft => Strings.TableAlignLeft,
        TableOp.AlignCenter => Strings.TableAlignCenter,
        TableOp.AlignRight => Strings.TableAlignRight,
        _ => Strings.MenuDeleteColumn,
    };

    /// <summary>The formatting keys, in the source and in an open block; the window handles them.</summary>
    public static KeyGesture? KeyFor(FormatCommand command) => Gestures.Value.GetValueOrDefault(command);

    public static FormatCommand? FormatFor(KeyEventArgs e)
    {
        foreach (var (command, gesture) in Gestures.Value)
            if (gesture.Matches(e))
                return command;
        return null;
    }

    private static readonly Lazy<IReadOnlyDictionary<FormatCommand, KeyGesture>> Gestures = new(() =>
    {
        var gestures = new Dictionary<FormatCommand, KeyGesture>();
        foreach (var command in Enum.GetValues<FormatCommand>())
            if (Written(command) is { } written)
                gestures[command] = CommandKey.OnPlatform(written);
        return gestures;
    });

    private static KeyGesture? Written(FormatCommand command) => command switch
    {
        Bold => new KeyGesture(Key.B, KeyModifiers.Control),
        Italic => new KeyGesture(Key.I, KeyModifiers.Control),
        Code => new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Shift),
        Link => new KeyGesture(Key.K, KeyModifiers.Control),
        Heading1 => new KeyGesture(Key.D1, KeyModifiers.Control | KeyModifiers.Shift),
        Heading2 => new KeyGesture(Key.D2, KeyModifiers.Control | KeyModifiers.Shift),
        Heading3 => new KeyGesture(Key.D3, KeyModifiers.Control | KeyModifiers.Shift),
        Tick => new KeyGesture(Key.X, KeyModifiers.Control | KeyModifiers.Shift),
        Strikethrough => new KeyGesture(Key.D, KeyModifiers.Control | KeyModifiers.Shift),
        Highlight => new KeyGesture(Key.H, KeyModifiers.Control | KeyModifiers.Shift),
        FormatCommand.Math => new KeyGesture(Key.M, KeyModifiers.Control | KeyModifiers.Shift),
        Clear => new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Shift),
        _ => null,
    };

    public static string Tooltip(FormatCommand command) => command switch
    {
        Bold => Strings.FormatBold,
        Italic => Strings.FormatItalic,
        Code => Strings.FormatCode,
        Link => Strings.FormatLink,
        Heading1 => string.Format(Strings.FormatHeading, 1),
        Heading2 => string.Format(Strings.FormatHeading, 2),
        Heading3 => string.Format(Strings.FormatHeading, 3),
        BulletedList => Strings.InsertBulletedList,
        NumberedList => Strings.InsertNumberedList,
        Quote => Strings.FormatQuote,
        CodeBlock => Strings.InsertCodeBlock,
        FormatCommand.Image => Strings.FormatImage,
        Table => Strings.InsertTable,
        Note => Strings.InsertNote,
        Strikethrough => Strings.FormatStrikethrough,
        Highlight => Strings.FormatHighlight,
        Superscript => Strings.FormatSuperscript,
        Subscript => Strings.FormatSubscript,
        FormatCommand.Math => Strings.FormatMath,
        Clear => Strings.FormatClear,
        _ => command.ToString(),
    };

    private void UpdateFormatting()
    {
        foreach (var group in _formatGroups)
            group.IsVisible = FormattingShown;
        foreach (var (command, button) in _buttons)
            button.IsVisible = TextFormatting.Supports(command, Markdown);
        _tableTools.IsVisible = FormattingShown && InTable;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == FormattingShownProperty || change.Property == InTableProperty)
            UpdateFormatting();
        else if (change.Property == EditOpenProperty)
            _editActions.IsVisible = EditOpen;
    }
}
