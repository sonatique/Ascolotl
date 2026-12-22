using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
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

/// <summary>The spelling list under the problems: the document's misspellings,
/// each a click away from its line.</summary>
public sealed class SpellingPaneTests
{
    private static (MainWindow Window, MainWindowViewModel Vm) OpenWithMisspellings()
    {
        var (window, vm) = Open("One.\n\nTwo.\n\nThree.\n", EditorMode.Split);
        vm.ShowOutlinePane = true;
        vm.ShowSpellingPane = true;
        vm.SelectedDocument!.SpellingDiagnostics =
        [
            new DocumentDiagnostic(4, 0, 5, DiagnosticSeverity.Warning, "wrods",
                Category: DiagnosticCategory.Spelling),
            new DocumentDiagnostic(0, 0, 3, DiagnosticSeverity.Warning, "Onne",
                Category: DiagnosticCategory.Spelling),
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

    private static void Press(Window window, KeyGesture gesture)
    {
        window.KeyPress(gesture.Key, (RawInputModifiers)gesture.KeyModifiers, PhysicalKey.None, null);
        Pump(window);
    }

    [AvaloniaFact]
    public void ListsTheMisspellings_InTheChecksOrder_AndAClickGoesToTheLine()
    {
        var (window, vm) = OpenWithMisspellings();
        var list = window.FindControl<ListBox>("SpellingList")!;
        Assert.Equal(2, list.ItemCount);
        Assert.Equal("wrods", Assert.IsType<DocumentDiagnostic>(list.Items[0]).Message);
        Assert.Equal(0, window.FindControl<ListBox>("ProblemsList")!.ItemCount);

        Click(window, list.ContainerFromIndex(0)!);

        var editor = window.GetVisualDescendants().OfType<TextEditor>().First(e => e.IsEffectivelyVisible);
        Assert.Equal(5, editor.TextArea.Caret.Line);
        Assert.Contains("wrods", vm.StatusText);
    }

    [AvaloniaFact]
    public void ItStaysOutOfTheProblemsList()
    {
        var (window, vm) = OpenWithMisspellings();
        vm.SelectedDocument!.Diagnostics =
            [new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Warning, "Second problem")];
        Pump(window);

        Assert.Equal(1, window.FindControl<ListBox>("ProblemsList")!.ItemCount);
        Assert.Equal(2, window.FindControl<ListBox>("SpellingList")!.ItemCount);
    }

    [AvaloniaFact]
    public void ItsCross_HidesOnlyTheSpellingList_AndTheToggleBringsItBack()
    {
        var (window, vm) = OpenWithMisspellings();
        var pane = window.FindControl<Control>("SpellingPane")!;
        Assert.True(pane.IsVisible);

        Click(window, window.FindControl<Button>("SpellingCloseButton")!);
        Assert.False(vm.ShowSpellingPane);
        Assert.False(pane.IsVisible);
        Assert.True(window.FindControl<Border>("ProblemsPane")!.IsVisible);

        vm.ToggleSpellingPaneCommand.Execute(null);
        Pump(window);
        Assert.True(pane.IsVisible);
    }

    [AvaloniaFact]
    public void ItsToggle_FromAHiddenSidebar_BringsTheSidebarIn()
    {
        var (window, vm) = Open("One.\n", EditorMode.Split);
        vm.ShowOutlinePane = false;
        Pump(window);

        vm.ToggleSpellingPaneCommand.Execute(null);
        Pump(window);

        Assert.True(vm.ShowOutlinePane);
        Assert.True(vm.ShowSpellingPane);
        Assert.True(window.FindControl<Control>("SpellingPane")!.IsVisible);
    }

    [AvaloniaFact]
    public void TheEmptyList_SaysWhetherTheCheckIsOff()
    {
        var (window, vm) = Open("One.\n", EditorMode.Split);
        vm.ShowOutlinePane = true;
        vm.ShowSpellingPane = true;
        Pump(window);
        var empty = window.FindControl<TextBlock>("SpellingEmptyText")!;
        Assert.True(empty.IsVisible);
        Assert.Equal(Strings.NoSpellingErrors, empty.Text);

        vm.CheckSpelling = false;
        Pump(window);

        Assert.True(empty.IsVisible);
        Assert.Equal(Strings.SpellingOff, empty.Text);
        Assert.Equal(Strings.SpellingOff, vm.SpellingEmptyText);
    }

    [AvaloniaFact]
    public void F8_WalksTheMisspellings_FromTheRowPicked()
    {
        var (window, vm) = OpenWithMisspellings();
        var list = window.FindControl<ListBox>("SpellingList")!;

        Click(window, list.ContainerFromIndex(0)!); // wrods, line 5
        Assert.True(vm.SpellingInFront);
        Assert.Same(vm.CurrentSpelling, list.SelectedItem);

        Press(window, new KeyGesture(Key.F8)); // the check's next row, above it in the text
        Assert.Contains("Onne", vm.StatusText);
        Assert.Same(vm.CurrentSpelling, list.SelectedItem);

        Press(window, new KeyGesture(Key.F8)); // round again
        Assert.Contains("wrods", vm.StatusText);

        Press(window, new KeyGesture(Key.F8, KeyModifiers.Shift));
        Assert.Contains("Onne", vm.StatusText);
    }

    [AvaloniaFact]
    public void ShiftF8_WithNothingChosen_GoesToTheLastMisspelling()
    {
        var (window, vm) = OpenWithMisspellings();
        vm.SpellingInFront = true;

        Press(window, new KeyGesture(Key.F8, KeyModifiers.Shift));

        Assert.Contains("Onne", vm.StatusText); // the last row the check found
        Assert.NotNull(vm.CurrentSpelling);
        Assert.Same(vm.CurrentSpelling, window.FindControl<ListBox>("SpellingList")!.SelectedItem);
    }

    [AvaloniaFact]
    public void F8_FollowsTheKeyboardIntoEitherList()
    {
        var (window, vm) = OpenWithMisspellings();
        vm.SelectedDocument!.Diagnostics =
            [new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Warning, "Second problem")];
        Pump(window);

        window.FindControl<ListBox>("SpellingList")!.ContainerFromIndex(0)!.Focus();
        Pump(window);
        Assert.True(vm.SpellingInFront);

        window.FindControl<ListBox>("ProblemsList")!.ContainerFromIndex(0)!.Focus();
        Pump(window);
        Assert.False(vm.SpellingInFront);
    }

    [AvaloniaFact]
    public void F8_ReturnsToTheProblems_WhenAProblemRowIsPicked()
    {
        var (window, vm) = OpenWithMisspellings();
        vm.SelectedDocument!.Diagnostics =
            [new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Warning, "Second problem")];
        Pump(window);

        Click(window, window.FindControl<ListBox>("SpellingList")!.ContainerFromIndex(0)!);
        Assert.True(vm.SpellingInFront);

        Click(window, window.FindControl<ListBox>("ProblemsList")!.ContainerFromIndex(0)!);
        Assert.False(vm.SpellingInFront);

        Press(window, new KeyGesture(Key.F8));
        Assert.Contains("Second problem", vm.StatusText);
    }

    [AvaloniaFact]
    public void HidingTheSpellingList_ReturnsTheWalkToTheProblems()
    {
        var (window, vm) = OpenWithMisspellings();
        vm.SpellingInFront = true;

        vm.CheckSpelling = false; // nothing to walk: the key says why
        Pump(window);
        Press(window, new KeyGesture(Key.F8));
        Assert.Equal(Strings.SpellingOff, vm.StatusText);

        vm.ShowSpellingPane = false;
        Pump(window);
        Assert.False(vm.SpellingInFront);

        vm.SelectedDocument!.Diagnostics =
            [new DocumentDiagnostic(2, 0, 4, DiagnosticSeverity.Error, "Third problem")];
        Press(window, new KeyGesture(Key.F8));
        Assert.Contains("Third problem", vm.StatusText);
    }

    /// <summary>The window goes to the back, as the system tells it.</summary>
    private static void Leave(Window window)
    {
        var system = window.PlatformImpl!;
        foreach (var tells in new[] { "LostFocus", "Deactivated" })
            ((Action?)system.GetType().GetProperty(tells)!.GetValue(system))?.Invoke();
        PumpRender(window);
    }

    [AvaloniaFact]
    public void AClickOnAWordDownALongTable_ShowsTheWordMidView_AndLeavingTheWindowLeavesTheScroll()
    {
        var rows = string.Concat(Enumerable.Range(1, 60).Select(i => $"| row {i} | text {i}\n")).Replace("text 50\n", "cooded\n");
        // A footnote above: its text is drawn at the end of the page, a block of its own.
        var source = "Paragraph 0.footnote:[A note.]\n\n" + string.Concat(Enumerable.Range(1, 20).Select(i => $"Paragraph {i}.\n\n")) + "|===\n" + rows + "|===\n";
        var (window, vm) = Open(source, EditorMode.Wysiwyg);
        vm.ShowOutlinePane = true;
        vm.ShowSpellingPane = true;
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains("cooded"));
        var column = lines[line].IndexOf("cooded", StringComparison.Ordinal) + 1;
        vm.SelectedDocument!.SpellingDiagnostics =
            [new DocumentDiagnostic(line, column, column + 6, DiagnosticSeverity.Warning, "cooded", Category: DiagnosticCategory.Spelling)];
        PumpRender(window);

        Click(window, window.FindControl<ListBox>("SpellingList")!.ContainerFromIndex(0)!);
        PumpRender(window);

        var scroll = Preview(window).FindControl<ScrollViewer>("PreviewScroll")!;
        var word = Preview(window).GetVisualDescendants().OfType<TextBlock>().Single(t => PageSpelling.ShownText(t).Contains("cooded"));
        var y = word.TranslatePoint(new Point(0, word.Bounds.Height / 2), scroll)!.Value.Y;
        Assert.InRange(y, scroll.Viewport.Height * 0.3, scroll.Viewport.Height * 0.7);
        var focused = Assert.IsAssignableFrom<Visual>(window.FocusManager!.GetFocusedElement());
        Assert.True(word.GetVisualAncestors().Contains(focused), $"the keyboard is on {focused}, not on the word's table"); // the outline with it

        scroll.Offset = new Vector(0, 0); // read elsewhere
        Pump(window);
        Leave(window);
        Assert.Equal(0, scroll.Offset.Y);
    }

    [AvaloniaFact]
    public void DraggingItsTopEdge_ResizesTheList()
    {
        var (window, _) = OpenWithMisspellings();
        var handle = window.FindControl<Border>("SpellingResizeHandle")!;
        var pane = window.FindControl<Border>("SpellingPane")!;
        var before = pane.Bounds.Height;

        var p = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, 2), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseMove(p - new Vector(0, 40));
        window.MouseUp(p - new Vector(0, 40), MouseButton.Left);
        Pump(window);

        Assert.True(pane.Bounds.Height > before, $"height {before} -> {pane.Bounds.Height}");
        Assert.True(window.SpellingPaneHeight > 0);
    }
}
