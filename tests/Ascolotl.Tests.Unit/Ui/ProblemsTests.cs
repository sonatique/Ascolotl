using Ascolotl.App.Views;
using Ascolotl.Core.Models;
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
}
