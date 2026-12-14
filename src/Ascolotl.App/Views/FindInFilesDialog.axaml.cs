using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;

namespace Ascolotl.App.Views;

public sealed record FindHitRow(string Display, SearchHit Hit);

public partial class FindInFilesDialog : Window
{
    private readonly string _folder;
    private readonly ObservableCollection<FindHitRow> _rows = [];
    private CancellationTokenSource? _search;

    public SearchHit? Result { get; private set; }

    /// <summary>For the XAML loader, which needs one; the app passes the folder.</summary>
    public FindInFilesDialog()
    {
        InitializeComponent();
        _folder = "";
        ResultsList.ItemsSource = _rows;
    }

    public FindInFilesDialog(string folder) : this()
    {
        _folder = folder;
        Opened += (_, _) => QueryBox.Focus();
    }

    private async void OnSearchClick(object? sender, RoutedEventArgs e) => await SearchAsync();

    private async void OnQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && ResultsList.ItemCount > 0)
        {
            ResultsList.Focus();
            if (ResultsList.SelectedIndex < 0) ResultsList.SelectedIndex = 0;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SearchAsync();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private async Task SearchAsync()
    {
        _search?.Cancel();
        _search = new CancellationTokenSource();
        var token = _search.Token;
        _rows.Clear();
        Result = null;

        var query = QueryBox.Text ?? "";
        if (query.Length == 0) return;

        StatusText.Text = Strings.FindSearching;
        // The boxes are the window's: read them here, on the UI thread, not in the search.
        var matchCase = MatchCaseBox.IsChecked == true;
        var wholeWord = WholeWordBox.IsChecked == true;
        var regex = RegexBox.IsChecked == true;
        try
        {
            var hits = await Task.Run(() => FolderSearch.Find(
                _folder, query, matchCase, wholeWord, regex,
                maxResults: 1000, cancellationToken: token), token);
            if (token.IsCancellationRequested) return;

            foreach (var hit in hits)
                _rows.Add(new FindHitRow(
                    $"{Path.GetRelativePath(_folder, hit.Path)}:{hit.Line + 1}: {hit.Text.Trim()}",
                    hit));
            StatusText.Text = _rows.Count == 0
                ? Strings.FindNoResults
                : string.Format(Strings.FindResultCount, _rows.Count);
            if (_rows.Count > 0) ResultsList.SelectedIndex = 0;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void OpenSelected()
    {
        if (ResultsList.SelectedItem is not FindHitRow row) return;
        Result = row.Hit;
        Close();
    }

    private void OnResultOpen(object? sender, TappedEventArgs e) => OpenSelected();

    private void OnResultsKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up && ResultsList.SelectedIndex <= 0)
        {
            QueryBox.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        OpenSelected();
    }

    protected override void OnClosed(EventArgs e)
    {
        _search?.Cancel();
        base.OnClosed(e);
    }
}
