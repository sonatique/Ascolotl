using Ascolotl.App.Views;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class DialogWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dialogs-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static void Pump(Window window, int rounds = 5)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static void PumpUntil(Window window, Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Thread.Sleep(10);
        }
        Pump(window);
    }

    /// <summary>The window's UI thread: an await inside a handler comes back through the dispatcher,
    /// which <see cref="Pump"/> runs. The headless runner installs no context of its own, so a
    /// continuation would otherwise land on a thread pool thread and never reach the list.</summary>
    private sealed class DispatcherContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) =>
            Dispatcher.UIThread.Post(() => callback(state));
    }

    /// <summary>Shows the dialog over a window, as the app does: without an owner it takes no focus.</summary>
    private static Window Show(Window dialog)
    {
        var owner = new Window { Width = 500, Height = 400 };
        owner.Show();
        dialog.Show(owner);
        // The Opened handlers move the focus themselves: let them run before the test does.
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Pump(dialog);
        return owner;
    }

    private void WriteDocuments()
    {
        File.WriteAllText(Path.Combine(_folder, "guide.adoc"), "= Guide\n\nHello dialog.\n");
        File.WriteAllText(Path.Combine(_folder, "other.adoc"), "= Other\n\nNothing to find.\n");
    }

    private static MainWindowViewModel NewViewModel() =>
        new(new MockFileService(), new MockDialogService(), new MockRenderService(),
            new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), debounceMs: 0);

    private static Button ButtonWith(Window window, string content) =>
        window.GetVisualDescendants().OfType<Button>().First(button => button.Content as string == content);

    private FindHitRow Row() =>
        new("guide.adoc:3: Hello dialog.", new SearchHit(Path.Combine(_folder, "guide.adoc"), 2, 1, "Hello dialog."));

    private static void Press(Control control, Key key) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    [AvaloniaFact]
    public void FindInFiles_EnterOnAHit_OpensIt()
    {
        var dialog = new FindInFilesDialog(); // the XAML loader's one: the list is filled here by hand
        var owner = Show(dialog);
        try
        {
            var results = dialog.FindControl<ListBox>("ResultsList")!;
            results.ItemsSource = new[] { Row() };
            results.SelectedIndex = 0;
            results.Focus();
            Pump(dialog);

            Press(results, Key.Enter);
            Pump(dialog);

            Assert.NotNull(dialog.Result);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void FindInFiles_DownInTheQueryBox_MovesIntoTheHits()
    {
        var dialog = new FindInFilesDialog();
        var owner = Show(dialog);
        try
        {
            var box = dialog.FindControl<TextBox>("QueryBox")!;
            var results = dialog.FindControl<ListBox>("ResultsList")!;
            results.ItemsSource = new[] { Row() };
            box.Focus();
            Pump(dialog);

            Press(box, Key.Down);
            Pump(dialog, 10);

            // The list takes the keyboard in the app; a headless TextBox takes it back after the key.
            Assert.Equal(0, results.SelectedIndex);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void FindInFiles_EscapeClosesIt_FromTheQueryBoxOrTheHits()
    {
        WriteDocuments();
        var dialog = new FindInFilesDialog(_folder);
        var owner = Show(dialog);
        try
        {
            var box = dialog.FindControl<TextBox>("QueryBox")!;
            box.Focus();
            Pump(dialog);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(dialog);
            Assert.False(dialog.IsVisible);

            var again = new FindInFilesDialog(_folder);
            var secondOwner = Show(again);
            try
            {
                var results = again.FindControl<ListBox>("ResultsList")!;
                Press(results, Key.Escape);
                Pump(again);
                Pump(again);
                Assert.False(again.IsVisible);
            }
            finally
            {
                again.Close();
                secondOwner.Close();
            }
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void FindInFiles_Search_PutsTheHitsInTheList()
    {
        WriteDocuments();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherContext());
        var dialog = new FindInFilesDialog(_folder);
        var owner = Show(dialog);
        try
        {
            var box = dialog.FindControl<TextBox>("QueryBox")!;
            var results = dialog.FindControl<ListBox>("ResultsList")!;
            var status = dialog.FindControl<TextBlock>("StatusText")!;

            box.Text = "Hello";
            ButtonWith(dialog, Strings.FindSearch).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Strings.FindSearching, status.Text);
            PumpUntil(dialog, () => results.ItemCount > 0);

            var row = Assert.IsType<FindHitRow>(Assert.Single(results.Items.Cast<object>()));
            Assert.Equal("guide.adoc:3: Hello dialog.", row.Display);
            Assert.Equal(Path.Combine(_folder, "guide.adoc"), row.Hit.Path);
            Assert.Equal(2, row.Hit.Line);
            Assert.Equal(0, results.SelectedIndex);
            Assert.Equal(string.Format(Strings.FindResultCount, 1), status.Text);

            box.Text = "hello";
            dialog.FindControl<CheckBox>("MatchCaseBox")!.IsChecked = true;
            ButtonWith(dialog, Strings.FindSearch).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpUntil(dialog, () => status.Text == Strings.FindNoResults);
            Assert.Empty(results.Items.Cast<object>());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void QuickOpen_FilterNarrowsTheList_AndEscapeClosesItFromTheList()
    {
        WriteDocuments();
        var dialog = new QuickOpenDialog(QuickOpenDialog.FilesIn(_folder));
        var owner = Show(dialog);
        try
        {
            var filter = dialog.FindControl<TextBox>("FilterBox")!;
            var list = dialog.FindControl<ListBox>("FilesList")!;
            Assert.Equal(2, list.ItemCount);

            filter.Text = "gui";
            Pump(dialog);
            Assert.Equal(1, list.ItemCount);
            Assert.Contains("guide.adoc", ((QuickFile)list.Items[0]!).Display);

            list.Focus();
            Pump(dialog);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(dialog);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void QuickOpen_BackspaceOverTheList_TakesALetterBack()
    {
        WriteDocuments();
        var dialog = new QuickOpenDialog(QuickOpenDialog.FilesIn(_folder));
        var owner = Show(dialog);
        try
        {
            var filter = dialog.FindControl<TextBox>("FilterBox")!;
            var list = dialog.FindControl<ListBox>("FilesList")!;
            filter.Text = "gu";
            Pump(dialog);
            Assert.Equal(1, list.ItemCount);

            Press(list, Key.Back);
            Pump(dialog, 10);

            Assert.Equal("g", filter.Text);
            Assert.True(filter.IsKeyboardFocusWithin);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void QuickOpen_EnterOnAFile_OpensIt()
    {
        WriteDocuments();
        var dialog = new QuickOpenDialog(QuickOpenDialog.FilesIn(_folder));
        var owner = Show(dialog);
        try
        {
            var filter = dialog.FindControl<TextBox>("FilterBox")!;
            var list = dialog.FindControl<ListBox>("FilesList")!;
            filter.Text = "other";
            Pump(dialog);
            list.Focus();
            Pump(dialog);
            dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump(dialog);

            Assert.Equal(Path.Combine(_folder, "other.adoc"), dialog.Result);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void Preferences_OkAppliesTheBoxes_AndCloses()
    {
        var vm = NewViewModel();
        vm.CheckSpelling = true;
        var dialog = new PreferencesDialog(vm);
        var owner = Show(dialog);
        try
        {
            var check = dialog.FindControl<CheckBox>("CheckSpellingBox")!;
            Assert.True(check.IsChecked);
            check.IsChecked = false;

            ButtonWith(dialog, Strings.OK).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(dialog);

            Assert.False(vm.CheckSpelling);
            Assert.False(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void Preferences_ResetPutsEveryBoxBack_AndStaysOpen()
    {
        var vm = NewViewModel();
        var dialog = new PreferencesDialog(vm);
        var owner = Show(dialog);
        try
        {
            dialog.FindControl<CheckBox>("CheckSpellingBox")!.IsChecked = false;
            dialog.FindControl<CheckBox>("SyncBox")!.IsChecked = false;

            ButtonWith(dialog, Strings.PreferencesResetDefaults).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(dialog);

            Assert.True(dialog.FindControl<CheckBox>("CheckSpellingBox")!.IsChecked);
            Assert.True(dialog.FindControl<CheckBox>("SyncBox")!.IsChecked);
            Assert.True(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void Preferences_ListsTheIgnoredWords_AndRemoveIsHarmlessWithNoneChosen()
    {
        var vm = NewViewModel();
        var dialog = new PreferencesDialog(vm);
        var owner = Show(dialog);
        try
        {
            var list = dialog.FindControl<ListBox>("IgnoredWordsList")!;
            Assert.Same(vm.IgnoredWords, list.ItemsSource);
            Assert.Null(list.SelectedItem);

            ButtonWith(dialog, Strings.PreferencesRemoveWord).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(dialog);

            Assert.True(dialog.IsVisible);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void GoToLine_ShowsTheCurrentLine_AndEscapeClosesWithoutALine()
    {
        var dialog = new GoToLineDialog(3, 10);
        var owner = Show(dialog);
        try
        {
            var box = dialog.FindControl<TextBox>("LineBox")!;
            Assert.Equal("3", box.Text);

            box.Focus();
            Pump(dialog);
            dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump(dialog);

            Assert.False(dialog.IsVisible);
            Assert.Null(dialog.Result);
        }
        finally
        {
            dialog.Close();
            owner.Close();
        }
    }
}
