using Ascolotl.App.Views;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Spelling;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class PreferencesDialogTests
{
    private static MainWindowViewModel NewViewModel() =>
        new(new MockFileService(), new MockDialogService(), new MockRenderService(),
            new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), debounceMs: 0);

    private static void Click(Window dialog, string button) =>
        dialog.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == button)
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static MainWindowViewModel ChangedViewModel()
    {
        var vm = NewViewModel();
        vm.CheckSpelling = false;
        vm.AutoSave = true;
        vm.AutoSaveIntervalSeconds = 120;
        vm.ShowTitleAndToc = true;
        vm.SyncScrolling = false;
        vm.PagePreview = true;
        vm.EditorWordWrap = true;
        vm.HamburgerMenu = false;
        vm.AccessiblePdf = true;
        return vm;
    }

    [AvaloniaFact]
    public void MadeWithoutAViewModel_KeepsItsDesignPreview()
    {
        var dialog = new PreferencesDialog();

        Assert.NotNull(dialog);
    }

    [AvaloniaFact]
    public void ShowsTheSettingsOfItsViewModel()
    {
        var vm = NewViewModel();
        vm.CheckSpelling = false;

        var dialog = new PreferencesDialog(vm);

        Assert.False(dialog.FindControl<CheckBox>("CheckSpellingBox")!.IsChecked);
        var interval = dialog.FindControl<ComboBox>("AutoSaveIntervalBox")!;
        Assert.Equal(new[] { 10, 30, 60, 120, 300 }, interval.Items.Cast<int>());
        Assert.Equal(vm.AutoSaveIntervalSeconds, interval.SelectedItem);
    }

    [AvaloniaFact]
    public void Reset_ThenOk_PutsEveryPreferenceBackToItsFirstValue()
    {
        var vm = ChangedViewModel();
        var dialog = new PreferencesDialog(vm);
        dialog.Show();

        try
        {
            Click(dialog, Strings.PreferencesResetDefaults);
            Click(dialog, Strings.OK);

            Assert.True(vm.CheckSpelling);
            Assert.False(vm.AutoSave);
            Assert.Equal(30, vm.AutoSaveIntervalSeconds);
            Assert.False(vm.ShowTitleAndToc);
            Assert.True(vm.SyncScrolling);
            Assert.False(vm.PagePreview);
            Assert.False(vm.EditorWordWrap);
            Assert.True(vm.HamburgerMenu);
            Assert.False(vm.AccessiblePdf);
        }
        finally
        {
            SpellCheck.Enabled = false; // OK turned spelling on app-wide: the next tests' editors must check nothing
        }
    }

    [AvaloniaFact]
    public void Reset_ThenCancel_KeepsTheSettings()
    {
        var vm = ChangedViewModel();
        var dialog = new PreferencesDialog(vm);
        dialog.Show();

        Click(dialog, Strings.PreferencesResetDefaults);
        Assert.True(dialog.FindControl<CheckBox>("CheckSpellingBox")!.IsChecked);
        Click(dialog, Strings.Cancel);

        Assert.False(vm.CheckSpelling);
        Assert.True(vm.AutoSave);
        Assert.Equal(120, vm.AutoSaveIntervalSeconds);
        Assert.False(vm.SyncScrolling);
        Assert.True(vm.EditorWordWrap);
        Assert.False(vm.HamburgerMenu);
    }
}
