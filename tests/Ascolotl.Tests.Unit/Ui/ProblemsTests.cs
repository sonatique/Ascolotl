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
}
