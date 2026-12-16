using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Ascolotl.App.Views;

/// <summary>The sizes a new table can have, as squares: the one under the pointer is the table's last cell.</summary>
internal static class TableSizePicker
{
    private const int Rows = 8, Columns = 8;

    /// <param name="pick">Takes the rows, the header among them, and the columns.</param>
    public static Flyout Create(Action<int, int> pick)
    {
        var size = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var squares = new UniformGrid { Rows = Rows, Columns = Columns };
        // Transient: the text being written keeps the keyboard.
        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Transient,
            Content = new StackPanel { Children = { squares, size } },
        };
        for (var i = 0; i < Rows * Columns; i++)
        {
            var (row, column) = (i / Columns + 1, i % Columns + 1);
            var square = new Button { Classes = { "table-size" }, Focusable = false };
            AutomationProperties.SetName(square, Size(row, column));
            square.PointerEntered += (_, _) => Show(row, column);
            square.Click += (_, _) =>
            {
                flyout.Hide();
                pick(row, column);
            };
            squares.Children.Add(square);
        }
        flyout.Opening += (_, _) => Show(2, 2);
        return flyout;

        static string Size(int rows, int columns) => $"{rows} × {columns}";

        void Show(int rows, int columns)
        {
            for (var i = 0; i < squares.Children.Count; i++)
                squares.Children[i].Classes.Set("in", i / Columns < rows && i % Columns < columns);
            size.Text = Size(rows, columns);
        }
    }
}
