using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The problems list under the outline: the document's errors and
/// warnings, each a click away from its line.</summary>
public sealed class ProblemsTests
{
    private static (MainWindow Window, MainWindowViewModel Vm) OpenWithProblems()
    {
        var (window, vm) = Open("One.\n\nTwo.\n\nThree.\n", EditorMode.Split);
        vm.ShowOutlinePane = true;
        Pump(window);
        vm.SelectedDocument!.Diagnostics =
        [
            new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Warning, "Second problem"),
            new DocumentDiagnostic(4, 0, 6, DiagnosticSeverity.Error, "Third problem"),
        ];
        Pump(window);
        return (window, vm);
    }

    private static void Click(Window window, Control control)
    {
        var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
    }

    [AvaloniaFact]
    public void ListsTheProblems_AndAClickGoesToTheLine()
    {
        var (window, vm) = OpenWithProblems();
        Assert.Equal(2, window.FindControl<ListBox>("ProblemsList")!.ItemCount);

        var row = window.GetVisualDescendants().OfType<ListBoxItem>()
            .Single(i => i.DataContext is DocumentDiagnostic d && d.Message == "Third problem");
        Click(window, row);

        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        Assert.Equal(5, editor.TextArea.Caret.Line);
        Assert.Contains("Third problem", vm.StatusText);
    }

    [AvaloniaFact]
    public void ItsCross_HidesOnlyTheProblems_AndTheToggleBringsThemBack()
    {
        var (window, vm) = OpenWithProblems();
        var pane = window.FindControl<Control>("ProblemsPane")!;
        Assert.True(pane.IsVisible);

        Click(window, window.FindControl<Button>("ProblemsCloseButton")!);
        Assert.False(vm.ShowProblemsPane);
        Assert.False(pane.IsVisible);
        Assert.True(window.FindControl<Border>("OutlinePane")!.IsVisible);

        vm.ToggleProblemsPaneCommand.Execute(null);
        Pump(window);
        Assert.True(pane.IsVisible);
    }

    [AvaloniaFact]
    public void ItsToggle_FromAHiddenSidebar_BringsTheSidebarIn()
    {
        var (window, vm) = OpenWithProblems();
        vm.ShowProblemsPane = false;
        vm.ShowOutlinePane = false;
        Pump(window);

        vm.ToggleProblemsPaneCommand.Execute(null);
        Pump(window);

        Assert.True(vm.ShowOutlinePane);
        Assert.True(vm.ShowProblemsPane);
        Assert.True(window.FindControl<Control>("ProblemsPane")!.IsVisible);
    }

    [AvaloniaFact]
    public void TheFilter_LimitsTheRows_ToErrorsOrWarnings()
    {
        var (window, vm) = OpenWithProblems();
        var list = window.FindControl<ListBox>("ProblemsList")!;

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Errors);
        Pump(window);
        Assert.Equal(1, list.ItemCount);
        Assert.Equal("Third problem", Assert.IsType<DocumentDiagnostic>(list.Items[0]).Message);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Warnings);
        Pump(window);
        Assert.Equal(1, list.ItemCount);
        Assert.Equal("Second problem", Assert.IsType<DocumentDiagnostic>(list.Items[0]).Message);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.All);
        Pump(window);
        Assert.Equal(2, list.ItemCount);
    }

    [AvaloniaFact]
    public void TheFilterMenu_AppliesItsChoice()
    {
        var (window, vm) = OpenWithProblems();
        var button = window.FindControl<Button>("ProblemsFilterButton")!;
        var flyout = Assert.IsType<MenuFlyout>(button.Flyout);
        flyout.ShowAt(button);
        Pump(window);

        var errors = flyout.Items.OfType<MenuItem>().Single(i => i.CommandParameter is DiagnosticFilter.Errors);
        Assert.NotNull(errors.Command);
        errors.Command!.Execute(errors.CommandParameter);
        Pump(window);
        flyout.Hide();

        Assert.Equal(DiagnosticFilter.Errors, vm.ProblemsFilter);
        Assert.Equal(1, window.FindControl<ListBox>("ProblemsList")!.ItemCount);
    }

    [AvaloniaFact]
    public void DraggingItsTopEdge_ResizesTheList()
    {
        var (window, _) = OpenWithProblems();
        var handle = window.FindControl<Border>("ProblemsResizeHandle")!;
        var pane = window.FindControl<Border>("ProblemsPane")!;
        var before = pane.Bounds.Height;

        var p = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseMove(p - new Vector(0, 40));
        window.MouseUp(p - new Vector(0, 40), MouseButton.Left);
        Pump(window);

        Assert.True(pane.Bounds.Height > before, $"height {before} -> {pane.Bounds.Height}");
        Assert.True(window.ProblemsPaneHeight > 0);
    }

    [AvaloniaFact]
    public void TheCurrentProblem_IsTheRowSelected()
    {
        var (window, vm) = OpenWithProblems();
        var list = window.FindControl<ListBox>("ProblemsList")!;

        vm.NextProblemCommand.Execute(null);
        Pump(window);

        Assert.NotNull(vm.CurrentProblem);
        Assert.Same(vm.CurrentProblem, list.SelectedItem);
    }

    [AvaloniaFact]
    public void NextProblem_KeepsToTheFilter()
    {
        var (window, vm) = OpenWithProblems();

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Errors);
        vm.NextProblemCommand.Execute(null);
        Pump(window);
        Assert.True(vm.CurrentProblem!.IsError);

        vm.NextProblemCommand.Execute(null); // one error: it wraps to itself
        Assert.True(vm.CurrentProblem!.IsError);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Warnings);
        vm.NextProblemCommand.Execute(null);
        Pump(window);
        Assert.True(vm.CurrentProblem!.IsWarning);
    }

    [AvaloniaFact]
    public void TheEmptyList_SaysWhatTheFilterLeftOut()
    {
        var (window, vm) = OpenWithProblems();
        vm.SelectedDocument!.Diagnostics =
        [
            new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Warning, "Second problem"),
        ];
        Pump(window);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Errors);
        Pump(window);
        var empty = window.FindControl<TextBlock>("ProblemsEmptyText")!;
        Assert.True(empty.IsVisible);
        Assert.Equal(Strings.NoErrors, empty.Text);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Warnings);
        Pump(window);
        Assert.False(empty.IsVisible);

        vm.SelectedDocument!.Diagnostics =
        [
            new DocumentDiagnostic(4, 0, 6, DiagnosticSeverity.Error, "Third problem"),
        ];
        Pump(window);
        Assert.True(empty.IsVisible);
        Assert.Equal(Strings.NoWarnings, empty.Text);
    }

    [AvaloniaFact]
    public void AnUnclassifiedSeverity_HasARowAndAnAccessibleName()
    {
        var (window, vm) = OpenWithProblems();
        var note = new DocumentDiagnostic(1, 0, 1, DiagnosticSeverity.Info, "A note");
        vm.SelectedDocument!.Diagnostics = [note, .. vm.SelectedDocument.Diagnostics];
        Pump(window);

        Assert.Equal(3, window.FindControl<ListBox>("ProblemsList")!.ItemCount);
        Assert.True(note.IsInfo);
        Assert.Contains(Strings.SeverityInfo, note.AccessibleName);

        vm.SetProblemsFilterCommand.Execute(DiagnosticFilter.Errors);
        Pump(window);
        Assert.Equal(1, window.FindControl<ListBox>("ProblemsList")!.ItemCount);
    }

    [AvaloniaFact]
    public void ThePalette_OffersTheFiltersAndTheSidebarSections()
    {
        var (_, vm) = OpenWithProblems();

        vm.CommandPalette.FilterText = Strings.CommandProblemsErrors;
        var errors = vm.CommandPalette.FilteredCommands.Single(c => c.Name == Strings.CommandProblemsErrors);
        errors.Execute();
        Assert.Equal(DiagnosticFilter.Errors, vm.ProblemsFilter);

        vm.ShowSpellingPane = false;
        vm.CommandPalette.FilterText = Strings.CommandToggleSpellingPane;
        var spelling = vm.CommandPalette.FilteredCommands.Single(c => c.Name == Strings.CommandToggleSpellingPane);
        spelling.Execute();
        Assert.True(vm.ShowSpellingPane);

        vm.CommandPalette.FilterText = Strings.CommandShowOutline;
        Assert.Contains(vm.CommandPalette.FilteredCommands, c => c.Name == Strings.CommandShowOutline);
    }

    [AvaloniaFact]
    public void ARenderThatFindsTheSameProblems_KeepsTheRows_AndAClickStillGoesToTheLine()
    {
        var (window, vm) = Open("Intro.\n\n[cols=\"1,1\"]\n|===\n|a |b\n|c\n|===\n", EditorMode.Split);
        vm.ShowOutlinePane = true;
        Pump(window);
        var problem = vm.Problems.First(p => p.Message.Contains("cell")); // the short row
        var rebuilt = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainWindowViewModel.Problems)) rebuilt++; };

        vm.SelectedDocument!.SourceText += "\nMore text.\n"; // below the table: the same problem
        vm.RequestRender(immediate: true);
        Pump(window);

        Assert.Equal(0, rebuilt);
        Click(window, window.GetVisualDescendants().OfType<ListBoxItem>()
            .First(i => i.DataContext is DocumentDiagnostic d && d.Message == problem.Message));
        Assert.Contains(problem.Message, vm.StatusText);
    }

    [AvaloniaFact]
    public void F8_AfterAnEditMovedTheProblems_CarriesOnFromTheCaret()
    {
        var (window, vm) = Open("One.\n\nTwo.\n\nThree.\n\nFour.\n\nFive.\n", EditorMode.Split);
        var doc = vm.SelectedDocument!;
        List<DocumentDiagnostic> At(int shift) =>
        [
            new(2 + shift, 0, 3, DiagnosticSeverity.Warning, "Second problem"),
            new(4 + shift, 0, 5, DiagnosticSeverity.Error, "Third problem"),
        ];
        doc.Diagnostics = At(0);
        vm.NextProblemCommand.Execute(null);
        Pump(window);
        Assert.Equal("Second problem", vm.CurrentProblem!.Message);

        // A line added above: every problem moves down one, and the caret with them.
        doc.Diagnostics = At(1);
        doc.CursorLine = 4; // 1-based: where Second problem is now
        vm.NextProblemCommand.Execute(null);
        Assert.Equal("Third problem", vm.CurrentProblem!.Message);

        doc.Diagnostics = At(2);
        doc.CursorLine = 7; // where Third problem is now
        vm.PreviousProblemCommand.Execute(null);
        Assert.Equal("Second problem", vm.CurrentProblem!.Message);
    }

    [AvaloniaFact]
    public void TheSecondOfTwoIdenticalProblems_StaysTheRowSelected()
    {
        var (window, vm) = OpenWithProblems();
        var list = window.FindControl<ListBox>("ProblemsList")!;
        // A file included twice reports the same warning twice: equal records.
        DocumentDiagnostic Twice() => new(-1, 0, 0, DiagnosticSeverity.Warning, "Included twice", "part.adoc", 3);
        var second = Twice();
        vm.SelectedDocument!.Diagnostics = [Twice(), second];
        Pump(window);

        Click(window, list.ContainerFromIndex(1)!);

        Assert.Same(second, vm.CurrentProblem);
        Assert.Equal(1, list.SelectedIndex);
    }

    [AvaloniaFact]
    public void TheList_ShowsFiveRows_UntilItsEdgeIsDragged()
    {
        var (window, vm) = OpenWithProblems();
        vm.SelectedDocument!.Diagnostics =
            [.. Enumerable.Range(0, 8).Select(i => new DocumentDiagnostic(i, 0, 1, DiagnosticSeverity.Warning, $"Problem {i}"))];
        Pump(window);

        var list = window.FindControl<ListBox>("ProblemsList")!;
        var row = list.GetVisualDescendants().OfType<ListBoxItem>().First();
        Assert.Equal(5, Math.Round(list.Bounds.Height / row.Bounds.Height));
    }

    [AvaloniaFact]
    public void PreviousProblem_FromNone_GoesToTheLast()
    {
        var (_, vm) = OpenWithProblems();

        vm.PreviousProblemCommand.Execute(null);

        Assert.Equal("Third problem", vm.CurrentProblem!.Message);
    }

    [AvaloniaFact]
    public void AShorterWindow_CapsTheDraggedHeight_AndATallerOneGivesItBack()
    {
        var (window, _) = OpenWithProblems();
        var pane = window.FindControl<Border>("ProblemsPane")!;
        window.ProblemsPaneHeight = 300;
        Pump(window);
        Assert.Equal(300, pane.Bounds.Height);

        window.Height = 400;
        Pump(window);
        Assert.True(pane.Bounds.Height < 300, $"height {pane.Bounds.Height}");
        Assert.Equal(300, window.ProblemsPaneHeight); // what the next run gets

        window.Height = 700;
        Pump(window);
        Assert.Equal(300, pane.Bounds.Height);
    }
    // b counts on five rows where three are written: the table warns, and the span has a fix.
    private const string LongSpan = "Intro.\n\n|===\n| A | B | C\n\n.3+| a .5+| b | c\n| d\n| e\n| f | g | h\n|===\n";

    private static (MainWindow Window, MainWindowViewModel Vm) OpenLongSpan(EditorMode mode = EditorMode.Wysiwyg)
    {
        var (window, vm) = Open(LongSpan, mode);
        vm.ShowOutlinePane = true;
        PumpRender(window);
        return (window, vm);
    }

    private static ListBoxItem Row(Window window, string containing) => window.GetVisualDescendants().OfType<ListBoxItem>()
        .Single(i => i.DataContext is DocumentDiagnostic d && d.Message.Contains(containing));

    private static Button? Shown(Control row, string text) => row.GetVisualDescendants().OfType<Button>()
        .SingleOrDefault(b => b.IsEffectivelyVisible && Label(b) == text);

    private static string? Label(Button b) => b.Content as string ?? (b.Content as TextBlock)?.Text;

    [AvaloniaFact]
    public void AClick_OpensTheProblem_WithItsAdviceAndButtons_AndASecondClickClosesIt()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");
        var hint = ((DocumentDiagnostic)row.DataContext!).Hint!;
        bool HintShown() => row.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == hint);
        Assert.False(HintShown());

        Click(window, row);
        Assert.True(vm.IsProblemOpen);
        Assert.True(HintShown());
        Assert.NotNull(Shown(row, string.Format(Strings.FixChangeSpan, ".5+", ".3+")));
        Assert.NotNull(Shown(row, Strings.ProblemShowInSource));

        Click(window, row.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible));
        Assert.False(vm.IsProblemOpen);
        Assert.False(HintShown());
    }

    [AvaloniaFact]
    public void Escape_ClosesTheOpenProblem()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");
        Click(window, row);
        row.Focus(); // after the click the page has the keyboard
        Pump(window);

        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(window);

        Assert.False(vm.IsProblemOpen);
    }

    [AvaloniaFact]
    public void OneClickOnAnotherRow_WhileOneIsOpen_OpensThatOne()
    {
        var (window, vm) = OpenLongSpan();
        Click(window, Row(window, "incomplete row"));
        var span = Row(window, "past the end");
        span.BringIntoView(); // the open row may have pushed it below the list's edge
        Pump(window);

        // The press and the release apart, as a hand makes them: what the press changes is laid out between.
        var p = span.TranslatePoint(new Point(span.Bounds.Width / 2, span.Bounds.Height / 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        Pump(window);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);

        Assert.True(vm.IsProblemOpen);
        Assert.Contains("past the end", vm.CurrentProblem!.Message);
        // Side by side they are level; in a narrow panel the second goes under the first.
        var (fix, source) = (Box(window, Shown(span, string.Format(Strings.FixChangeSpan, ".5+", ".3+"))!), Box(window, Shown(span, Strings.ProblemShowInSource)!));
        if (source.X > fix.X) Assert.Equal(fix.Y, source.Y, 0.5);
        else Assert.True(source.Y >= fix.Bottom);
    }

    [AvaloniaFact]
    public void MovingTheSelection_ClosesTheOpenProblem_ItsButtonsDoNotFollow()
    {
        var (window, vm) = OpenLongSpan();
        var span = Row(window, "past the end");
        Click(window, span);
        span.Focus();
        Pump(window);

        window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
        Pump(window);

        Assert.False(vm.IsProblemOpen);
        Assert.DoesNotContain(window.FindControl<ListBox>("ProblemsList")!.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Fix_ChangesTheSpan_AndOneUndoBringsItBack()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");
        Click(window, row);

        Click(window, Shown(row, string.Format(Strings.FixChangeSpan, ".5+", ".3+"))!);
        PumpRender(window);
        Assert.Contains(".3+| a .3+| b | c", vm.SelectedDocument!.SourceText);
        Assert.Empty(vm.SelectedDocument.Diagnostics);

        vm.UndoCommand.Execute(null);
        PumpRender(window);
        Assert.Equal(LongSpan, vm.SelectedDocument.SourceText);
    }

    [AvaloniaFact]
    public void AProblemWithoutAFix_HasNoFixButton()
    {
        var (window, _) = OpenLongSpan();
        var row = Row(window, "incomplete row");
        Click(window, row);

        var buttons = row.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(Label).ToList();
        Assert.Equal([Strings.ProblemShowInSource], buttons);
    }

    [AvaloniaFact]
    public void ShowInSource_OpensSplit_WithTheCaretOnTheProblem()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");
        Click(window, row);

        Click(window, Shown(row, Strings.ProblemShowInSource)!);
        Pump(window);

        Assert.Equal(EditorMode.Split, vm.EditorMode);
        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        Assert.Equal((6, 8), (editor.TextArea.Caret.Line, editor.TextArea.Caret.Column));
    }
    [AvaloniaFact]
    public void TheRowMenu_OffersTheFixAndTheSource_ForTheKeyboard()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");

        row.RaiseEvent(new ContextRequestedEventArgs());
        Pump(window);
        var menu = (ContextMenu)typeof(MainWindow).GetField("_problemMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
        var items = menu.ItemsSource!.OfType<MenuItem>().ToList();
        menu.Close();

        Assert.Equal(string.Format(Strings.FixChangeSpan, ".5+", ".3+"), items[0].Header);
        Assert.Equal(Strings.ProblemShowInSource, items[1].Header);
        items[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Contains(".3+| a .3+| b | c", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Enter_OpensTheProblem_AndTheKeyboardStaysInTheList()
    {
        var (window, vm) = OpenLongSpan();
        var row = Row(window, "past the end");
        window.FindControl<ListBox>("ProblemsList")!.SelectedItem = row.DataContext;
        row.Focus();
        Pump(window);

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(window);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs(Avalonia.Threading.DispatcherPriority.ApplicationIdle);
        Pump(window);

        Assert.True(vm.IsProblemOpen);
        Assert.True(row.IsFocused || row.IsKeyboardFocusWithin);
    }
    private static List<Border> Marks(Window window) => Preview(window).GetVisualDescendants().OfType<Border>()
        .Where(m => m.Classes.Contains("problem-mark") && m.IsEffectivelyVisible).ToList();

    private static TextBlock OnPage(Window window, string text) => Preview(window).GetVisualDescendants().OfType<TextBlock>()
        .First(t => t.IsEffectivelyVisible && (t.Inlines is { Count: > 0 } i ? i.Text : t.Text) == text);

    private static Rect Box(Window window, Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);

    [AvaloniaFact]
    public void ABlockWithAProblem_HasAMarkBesideIt_ThatOpensTheProblem()
    {
        var (window, vm) = OpenLongSpan();
        var mark = Assert.Single(Marks(window)); // two problems, one table
        var table = Preview(window).GetVisualDescendants().OfType<Grid>().First(g => g.Children.Count >= 9);
        Assert.True(Box(window, mark).Right <= Box(window, table).Left, "left of the table");
        Assert.Contains("past the end", ToolTip.GetTip(mark) as string);

        Click(window, mark);

        Assert.True(vm.IsProblemOpen);
        Assert.True(vm.ShowProblemsPane);
        Assert.NotNull(vm.CurrentProblem);
    }

    [AvaloniaFact]
    public void TheOpenSpanProblem_OutlinesItsCell_UntilTheNextClickOnThePage()
    {
        var (window, vm) = OpenLongSpan();
        Click(window, Row(window, "past the end"));
        PumpRender(window);

        var outline = Preview(window).GetVisualDescendants().OfType<Border>()
            .Single(o => o.BorderThickness == new Thickness(2) && !o.IsHitTestVisible && o.IsEffectivelyVisible);
        Assert.True(Box(window, outline).Contains(Box(window, OnPage(window, "b"))), "round the cell b");
        Assert.False(Box(window, outline).Contains(Box(window, OnPage(window, "a"))));

        Click(window, OnPage(window, "Intro."));
        PumpRender(window);
        Assert.False(outline.IsVisible);
    }

    [AvaloniaFact]
    public void AnEditThatFixesTheOpenProblem_ClosesIt_AndTakesTheMarkAndOutlineAway()
    {
        var (window, vm) = OpenLongSpan();
        Click(window, Row(window, "past the end"));
        PumpRender(window);

        vm.SelectedDocument!.SourceText = LongSpan.Replace(".5+", ".3+");
        vm.RequestRender(immediate: true);
        PumpRender(window);

        Assert.False(vm.IsProblemOpen);
        Assert.Empty(Marks(window));
        Assert.DoesNotContain(Preview(window).GetVisualDescendants().OfType<Border>(),
            o => o.BorderThickness == new Thickness(2) && !o.IsHitTestVisible && o.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void TheMarkAndTheOutline_GoToTheTable_NotToTheFootnotesAfterIt()
    {
        // The footnotes at the end of the page take the source line of the text that has the footnote.
        var (window, vm) = Open("Intro.footnote:[A note.]\n\n" + LongSpan["Intro.\n\n".Length..], EditorMode.Wysiwyg);
        vm.ShowOutlinePane = true;
        PumpRender(window);
        Click(window, Row(window, "past the end"));
        PumpRender(window);

        var table = Preview(window).GetVisualDescendants().OfType<Grid>().First(g => g.Children.Count >= 9);
        var mark = Assert.Single(Marks(window));
        Assert.InRange(Box(window, mark).Center.Y, Box(window, table).Top, Box(window, table).Bottom);
        var outline = Preview(window).GetVisualDescendants().OfType<Border>()
            .Single(o => o.BorderThickness == new Thickness(2) && !o.IsHitTestVisible && o.IsEffectivelyVisible);
        Assert.True(Box(window, outline).Contains(Box(window, OnPage(window, "b"))));
    }
}
