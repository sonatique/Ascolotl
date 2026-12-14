using Ascolotl.Core.Services;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Ascolotl.App.Views;

public sealed record QuickFile(string Path, string Display);

public partial class QuickOpenDialog : Window
{
    private readonly List<QuickFile> _all;

    public string? Result { get; private set; }

    public QuickOpenDialog()
    {
        InitializeComponent();
        _all = [];
        Opened += (_, _) => FilterBox.Focus();
    }

    public QuickOpenDialog(List<QuickFile> files) : this()
    {
        _all = files;

        FilterBox.TextChanged += (_, _) => Apply(FilterBox.Text ?? "");
        FilterBox.KeyDown += OnFilterKeyDown;
        Apply("");
    }

    /// <summary>The folder's documents, sorted by path. Reads the disk: run it off the UI thread.</summary>
    public static List<QuickFile> FilesIn(string folder) =>
        [.. FolderSearch.Documents(folder)
            .Select(path => new QuickFile(path, Path.GetRelativePath(folder, path)))
            .OrderBy(file => file.Display, StringComparer.OrdinalIgnoreCase)];

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            FilesList.Focus();
            if (FilesList.ItemCount > 0) FilesList.SelectedIndex = 0;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            OpenSelected();
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (!FilesList.IsFocused || string.IsNullOrEmpty(e.Text)) return;
        FilterBox.Text = (FilterBox.Text ?? "") + e.Text;
        FilterBox.Focus();
        FilterBox.CaretIndex = FilterBox.Text.Length;
        e.Handled = true;
    }

    private void Apply(string filter)
    {
        var items = string.IsNullOrEmpty(filter)
            ? _all
            : [.. _all.Where(file => file.Display.Contains(filter, StringComparison.OrdinalIgnoreCase))];
        FilesList.ItemsSource = items;
        if (items.Count > 0) FilesList.SelectedIndex = 0;
    }

    private void OnOpen(object? sender, TappedEventArgs e) => OpenSelected();

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Back)
        {
            FilterBox.Text = FilterBox.Text is { Length: > 0 } text ? text[..^1] : "";
            FilterBox.Focus();
            FilterBox.CaretIndex = FilterBox.Text?.Length ?? 0;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Up && FilesList.SelectedIndex <= 0)
        {
            FilterBox.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenSelected();
    }

    private void OpenSelected()
    {
        if (FilesList.SelectedItem is not QuickFile file) return;
        Result = file.Path;
        Close();
    }
}
