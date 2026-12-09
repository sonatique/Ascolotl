using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class EmptyStateTests
{
    private static (MainWindow Window, MainWindowViewModel Vm) OpenEmpty()
    {
        var vm = new MainWindowViewModel(new MockFileService(), new MockDialogService(), new MockRenderService(),
            new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), 0);
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    [AvaloniaFact]
    public void ImportChip_OffersEveryFormat_AndRunsTheImportCommand()
    {
        var files = new MockFileService();
        var vm = new MainWindowViewModel(files, new MockDialogService(), new MockRenderService(),
            new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), 0,
            importService: new Ascolotl.Export.DocumentImportService());
        var window = new MainWindow { DataContext = vm, Width = 1000, Height = 700 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var chip = window.GetVisualDescendants().OfType<EmptyStateView>().Single()
            .GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Import…");
        var flyout = Assert.IsType<MenuFlyout>(chip.Flyout);
        flyout.ShowAt(chip);
        Dispatcher.UIThread.RunJobs();
        var items = flyout.Items.OfType<MenuItem>().ToList();

        Assert.Equal(Enum.GetValues<ImportFormat>().Order(), items.Select(i => (ImportFormat)i.CommandParameter!).Order());
        var markdown = items.Single(i => (ImportFormat)i.CommandParameter! == ImportFormat.Markdown);
        Assert.NotNull(markdown.Command);
        markdown.Command!.Execute(markdown.CommandParameter);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, files.PickOpenFilePathCalled);
    }

    [AvaloniaFact]
    public void TypingOnTheEmptyState_StartsADocumentWithThatText()
    {
        var (window, vm) = OpenEmpty();

        window.KeyTextInput("H");
        PreviewEditingTests.Pump(window);
        var doc = Assert.Single(vm.Documents);
        Assert.Equal("H", doc.SourceText);
        var editor = Assert.Single(window.GetVisualDescendants().OfType<TextEditor>());
        Assert.Equal("H", editor.Text);
        Assert.True(editor.TextArea.IsFocused);

        window.KeyTextInput("i");
        PreviewEditingTests.Pump(window);
        Assert.Equal("Hi", editor.Text); // the editor took the next key
        vm.EditorMode = EditorMode.Source; // leaves the block, applying it
        PreviewEditingTests.Pump(window);
        Assert.Equal("Hi", doc.SourceText);
    }

    [AvaloniaFact]
    public void TypingOnTheEmptyState_LeavesReadingForWriting()
    {
        var (window, vm) = OpenEmpty();
        vm.EditorMode = EditorMode.Read;
        PreviewEditingTests.Pump(window);

        window.KeyTextInput("H");
        PreviewEditingTests.Pump(window);

        Assert.Equal(EditorMode.Wysiwyg, vm.EditorMode);
        Assert.Equal("H", Assert.Single(vm.Documents).SourceText);
    }

    [AvaloniaFact]
    public void SpaceOnTheEmptyState_StartsNoDocument()
    {
        var (window, vm) = OpenEmpty();

        window.KeyTextInput(" ");
        PreviewEditingTests.Pump(window);

        Assert.Empty(vm.Documents);
    }
}
