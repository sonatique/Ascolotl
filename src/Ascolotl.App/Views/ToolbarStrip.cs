using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Ascolotl.Core.Resources;

namespace Ascolotl.App.Views;

/// <summary>
/// The toolbar's groups in one row. The groups that don't fit fold, from the end, behind the »
/// button that closes the row, whose menu holds their commands: nothing on the toolbar is out of
/// reach in a narrow window. A folded group stays in the tree, outside the row's clipped bounds.
/// </summary>
public sealed class ToolbarStrip : Panel
{
    private const double OverflowWidth = 28;
    private readonly Button _overflow;
    private readonly MenuFlyout _overflowMenu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private readonly List<Control> _folded = [];

    public ToolbarStrip()
    {
        ClipToBounds = true;
        var geometry = Geometry.Parse("M7 7 L12 12 L7 17 M13 7 L18 12 L13 17");
        geometry.Transform = new ScaleTransform(16 / 24.0, 16 / 24.0);
        _overflow = new Button
        {
            Classes = { "format" },
            Focusable = false,
            Content = new Path { Classes = { "icon" }, Data = geometry, Stretch = Stretch.None, Width = 16, Height = 16 },
            Flyout = _overflowMenu,
        };
        ToolTip.SetTip(_overflow, Strings.ToolbarMore);
        AutomationProperties.SetName(_overflow, Strings.ToolbarMore);
        _overflowMenu.Opening += (_, _) => FillOverflowMenu();
        Children.Add(_overflow);
    }

    /// <summary>The groups now behind », in their order on the row.</summary>
    public IReadOnlyList<Control> Folded => _folded;

    private IEnumerable<Control> Groups => Children.Where(c => c != _overflow && c.IsVisible);

    protected override Size MeasureOverride(Size availableSize)
    {
        double total = 0, height = 0;
        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
            height = Math.Max(height, child.DesiredSize.Height);
        }
        _folded.Clear();
        var groups = Groups.ToList();
        total = groups.Sum(g => g.DesiredSize.Width);
        if (total > availableSize.Width)
        {
            double used = 0;
            var shown = 0;
            while (shown < groups.Count && used + groups[shown].DesiredSize.Width <= availableSize.Width - OverflowWidth)
                used += groups[shown++].DesiredSize.Width;
            _folded.AddRange(groups.Skip(shown));
            total = used + OverflowWidth;
        }
        return new Size(Math.Min(total, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var group in Groups)
        {
            var width = group.DesiredSize.Width;
            // A folded group goes past the clipped right edge: out of sight, out of reach of the mouse.
            group.Arrange(_folded.Contains(group) ? new Rect(finalSize.Width + 1, 0, width, finalSize.Height) : new Rect(x, 0, width, finalSize.Height));
            if (!_folded.Contains(group)) x += width;
        }
        _overflow.Arrange(_folded.Count > 0 ? new Rect(x, 0, OverflowWidth, finalSize.Height) : new Rect(finalSize.Width + 1, 0, OverflowWidth, finalSize.Height));
        return finalSize;
    }

    private void FillOverflowMenu()
    {
        _overflowMenu.Items.Clear();
        foreach (var group in _folded)
        {
            var buttons = group.GetLogicalDescendants().OfType<Button>().Where(b => b.IsVisible).ToList();
            if (buttons.Count == 0) continue;
            if (_overflowMenu.Items.Count > 0) _overflowMenu.Items.Add(new Separator());
            foreach (var button in buttons)
                _overflowMenu.Items.Add(ItemFor(button));
        }
    }

    /// <summary>A toolbar button as a menu item: its name, its icon, and what it does or the menu it opens.</summary>
    internal static MenuItem ItemFor(Button button)
    {
        var item = new MenuItem { Header = AutomationProperties.GetName(button), IsEnabled = button.IsEffectivelyEnabled };
        // An arrow button's icon says nothing in a menu, where the item's own arrow shows its submenu.
        var icon = button.Classes.Contains("arrow") ? null : button.Content switch
        {
            Path path => path.Data,
            Panel panel => panel.Children.OfType<Path>().FirstOrDefault()?.Data,
            _ => null,
        };
        if (icon is not null)
            item.Icon = new Path { Classes = { "icon" }, Data = icon, Stretch = Stretch.None, Width = 16, Height = 16 };
        if (button.Flyout is MenuFlyout menu)
            foreach (var entry in menu.Items)
                item.Items.Add(entry is MenuItem m ? Copy(m) : new Separator());
        else if (button.Command is { } command)
            (item.Command, item.CommandParameter) = (command, button.CommandParameter);
        else
            item.Click += (_, _) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return item;
    }

    // A copy, not the item itself: an item can't have two parents, and the toolbar's own menu keeps it.
    private static MenuItem Copy(MenuItem original)
    {
        var copy = new MenuItem
        {
            Header = original.Header,
            IsVisible = original.IsVisible,
            IsEnabled = original.IsEffectivelyEnabled,
            ToggleType = original.ToggleType,
            IsChecked = original.IsChecked,
            InputGesture = original.InputGesture,
        };
        ToolTip.SetTip(copy, ToolTip.GetTip(original));
        if (original.Items.Count > 0)
            foreach (var entry in original.Items)
                copy.Items.Add(entry is MenuItem m ? Copy(m) : new Separator());
        else if (original.Command is { } command)
            (copy.Command, copy.CommandParameter) = (command, original.CommandParameter);
        else
            copy.Click += (_, _) => original.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return copy;
    }
}
