using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Ascolotl.App.Views;

public partial class GoToLineDialog : Window
{
    private readonly int _current;
    private readonly int _max;

    public (int Line, int Column)? Result { get; private set; }

    /// <summary>For the XAML loader, which needs one; the app passes the caret's place.</summary>
    public GoToLineDialog()
    {
        InitializeComponent();
        _current = 1;
        _max = 1;
    }

    public GoToLineDialog(int current, int max) : this()
    {
        _max = Math.Max(1, max);
        _current = Math.Clamp(current, 1, _max);
        LineBox.Text = _current.ToString();
        Opened += (_, _) =>
        {
            LineBox.Focus();
            LineBox.SelectAll();
        };
    }

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (!TryRead(out var line, out var column)) return;
        Result = (line, column);
        Close();
    }

    private bool TryRead(out int line, out int column) =>
        TryRead(LineBox.Text, _current, _max, out line, out column);

    /// <summary>"12" goes to a line, "12:5" to a column in it, and "+10" or "-5" moves from the
    /// line in front. A line past the end stops at the last line.</summary>
    internal static bool TryRead(string? text, int current, int max, out int line, out int column)
    {
        line = 0;
        column = 1;
        text = (text ?? "").Trim();
        if (text.Length == 0) return false;

        var relative = text[0] is '+' or '-';
        var parts = text.Split(':', 2);
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) return false;
        if (parts.Length == 2
            && (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out column) || column < 1))
            return false;

        line = relative ? Math.Clamp(current + number, 1, max) : Math.Clamp(number, 1, max);
        return true;
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
