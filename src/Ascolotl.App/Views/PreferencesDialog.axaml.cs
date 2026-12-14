using Avalonia.Controls;
using Avalonia.Interactivity;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;

namespace Ascolotl.App.Views;

public partial class PreferencesDialog : Window
{
    private readonly MainWindowViewModel? _viewModel;

    /// <summary>The autosave intervals offered, in seconds; one the settings hold may be added too.</summary>
    private static readonly int[] AutoSaveIntervals = [10, 30, 60, 120, 300];

    /// <summary>For the XAML designer and previewer, which make one with no view model:
    /// the boxes then keep the state written in the XAML.</summary>
    public PreferencesDialog() : this(null) { }

    public PreferencesDialog(MainWindowViewModel? viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        if (viewModel is null) return;

        foreach (var seconds in AutoSaveIntervals)
            AutoSaveIntervalBox.Items.Add(seconds);
        IgnoredWordsList.ItemsSource = viewModel.IgnoredWords;
        viewModel.LoadIgnoredWordsCommand.Execute(null);
        ShowSettings(viewModel);
    }

    private void ShowSettings(MainWindowViewModel viewModel)
    {
        CheckSpellingBox.IsChecked = viewModel.CheckSpelling;
        AutoSaveBox.IsChecked = viewModel.AutoSave;
        TitleTocBox.IsChecked = viewModel.ShowTitleAndToc;
        SyncBox.IsChecked = viewModel.SyncScrolling;
        PagePreviewBox.IsChecked = viewModel.PagePreview;
        WordWrapBox.IsChecked = viewModel.EditorWordWrap;
        HamburgerBox.IsChecked = viewModel.HamburgerMenu;
        AccessiblePdfBox.IsChecked = viewModel.AccessiblePdf;

        var seconds = viewModel.AutoSaveIntervalSeconds;
        if (!AutoSaveIntervalBox.Items.Contains(seconds))
            AutoSaveIntervalBox.Items.Add(seconds);
        AutoSaveIntervalBox.SelectedItem = seconds;
    }

    private void OnRemoveIgnoredWord(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        if (IgnoredWordsList.SelectedItem is not string word) return;
        _viewModel.RemoveIgnoredWordCommand.Execute(word);
    }

    private void OnResetDefaults(object? sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        CheckSpellingBox.IsChecked = defaults.CheckSpelling;
        AutoSaveBox.IsChecked = defaults.AutoSave;
        AutoSaveIntervalBox.SelectedItem = defaults.AutoSaveIntervalSeconds;
        TitleTocBox.IsChecked = defaults.ShowTitleAndToc;
        SyncBox.IsChecked = defaults.SyncScrolling;
        PagePreviewBox.IsChecked = defaults.PagePreview;
        WordWrapBox.IsChecked = false; // not a setting: every start begins without it
        HamburgerBox.IsChecked = defaults.HamburgerMenu;
        AccessiblePdfBox.IsChecked = defaults.AccessiblePdf;
    }

    private void OnOpenDictionaries(object? sender, RoutedEventArgs e)
        => _viewModel?.OpenDictionaryFolderCommand.Execute(null);

    private void OnOkClick(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel)
        {
            viewModel.CheckSpelling = CheckSpellingBox.IsChecked == true;
            viewModel.AutoSave = AutoSaveBox.IsChecked == true;
            if (AutoSaveIntervalBox.SelectedItem is int seconds)
                viewModel.AutoSaveIntervalSeconds = seconds;
            viewModel.ShowTitleAndToc = TitleTocBox.IsChecked == true;
            viewModel.SyncScrolling = SyncBox.IsChecked == true;
            viewModel.PagePreview = PagePreviewBox.IsChecked == true;
            viewModel.EditorWordWrap = WordWrapBox.IsChecked == true;
            viewModel.HamburgerMenu = HamburgerBox.IsChecked == true;
            viewModel.AccessiblePdf = AccessiblePdfBox.IsChecked == true;
        }
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
