using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Ascolotl.Tests.Unit.Mocks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The handles beside the pointer that drag a block, or a table's row or column.</summary>
public sealed class DragHandleTests
{
    private static (MainWindow Window, MainWindowViewModel Vm) OpenPage(string text, string file = "doc.adoc")
    {
        var (window, vm) = Open(text, EditorMode.Wysiwyg);
        vm.ShowTitleAndToc = true;
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static Rect Text(Window window, string shown)
    {
        var text = Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).Trim().EndsWith(shown, StringComparison.Ordinal));
        return new Rect(text.TranslatePoint(default, window)!.Value, text.Bounds.Size);
    }

    /// <summary>The handles in view: a block's, then a row's, then a column's.</summary>
    private static List<Rect?> Handles(Window window) => [.. Preview(window).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("drag-handle"))
        .Select(b => b.IsVisible ? new Rect(b.TranslatePoint(default, window)!.Value, b.Bounds.Size) : (Rect?)null)];

    private static Rect HandleAt(Window window, string shown, int which)
    {
        window.MouseMove(Text(window, shown).Center);
        Pump(window);
        return Handles(window)[which]!.Value;
    }

    private static void Drag(Window window, Rect handle, Point to, bool drop = true)
    {
        window.MouseMove(handle.Center);
        window.MouseDown(handle.Center, MouseButton.Left);
        window.MouseMove(handle.Center + (to - handle.Center) / 2);
        window.MouseMove(to);
        Pump(window);
        if (!drop) return;
        PumpRender(window); // the open text was applied at the press: a drag lasts longer than its render
        window.MouseUp(to, MouseButton.Left);
        PumpRender(window);
    }

    private const string Blocks = "= Title\n\nOne.\n\n.Two's title\n[.lead]\nTwo.\n\n* three\n\nFour.\n";

    [AvaloniaTheory]
    [InlineData("One.", "Four.", true, "= Title\n\n.Two's title\n[.lead]\nTwo.\n\n* three\n\nFour.\n\nOne.\n")]
    [InlineData("One.", "three", false, "= Title\n\n.Two's title\n[.lead]\nTwo.\n\nOne.\n\n* three\n\nFour.\n")]
    [InlineData("Four.", "One.", false, "= Title\n\nFour.\n\nOne.\n\n.Two's title\n[.lead]\nTwo.\n\n* three\n")]
    [InlineData("Four.", "Title", false, "= Title\n\nFour.\n\nOne.\n\n.Two's title\n[.lead]\nTwo.\n\n* three\n")]   // the title stays the first
    [InlineData("Two.", "One.", false, "= Title\n\n.Two's title\n[.lead]\nTwo.\n\nOne.\n\n* three\n\nFour.\n")]
    [InlineData("Two.", "Two.", true, Blocks)]
    public void Block_GoesToTheLine(string dragged, string onto, bool below, string expected)
    {
        var (window, vm) = OpenPage(Blocks);
        var target = Text(window, onto);
        Drag(window, HandleAt(window, dragged, 0), new Point(target.X + 5, below ? target.Bottom : target.Top));
        Assert.Equal(expected, vm.SelectedDocument!.SourceText);
        if (expected == Blocks) return;
        vm.UndoCommand.Execute(null); // one step
        Assert.Equal(Blocks, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Handles_AreBesideWhatThePointerIsOn()
    {
        var (window, vm) = OpenPage("= Title\n\nOne.\n\n|===\n| A | B\n\n| a1 | b1\n| a2 | b2\n|===\n");
        window.MouseMove(Text(window, "Title").Center);
        Pump(window);
        Assert.All(Handles(window), h => Assert.Null(h)); // it stays where it is

        var one = Text(window, "One.");
        var handle = HandleAt(window, "One.", 0);
        Assert.InRange(handle.Right, one.X - 12, one.X);
        Assert.InRange(handle.Center.Y, one.Center.Y - 2, one.Center.Y + 2);
        Assert.Equal([true, false, false], Handles(window).Select(h => h is not null));

        HandleAt(window, "A", 2);
        Assert.Equal([true, false, true], Handles(window).Select(h => h is not null)); // the header row stays first
        var column = HandleAt(window, "b1", 2);
        var cell = Text(window, "b1");
        Assert.InRange(column.Center.X, cell.X, cell.X + 400);
        Assert.InRange(Handles(window)[1]!.Value.Center.Y, cell.Y, cell.Bottom);

        vm.EditorMode = EditorMode.Read;
        PumpRender(window);
        window.MouseMove(Text(window, "One.").Center);
        Pump(window);
        Assert.All(Handles(window), h => Assert.Null(h));
    }

    private const string Adoc = "Intro.\n\n[cols=\"1,^2,3\"]\n|===\n| A | B | C\n\n| a1 | b1 | c1\n| a2 | b2 | c2\n| a3 | b3 | c3\n|===\n";
    private const string Markdown = "Intro.\n\n| A | B | C |\n| --- | :-: | --- |\n| a1 | b1 | c1 |\n| a2 | b2 | c2 |\n| a3 | b3 | c3 |\n";

    [AvaloniaTheory]
    [InlineData(false, 1, "a1", "a3", "Intro.\n\n[cols=\"1,^2,3\"]\n|===\n| A | B | C\n\n| a2 | b2 | c2\n| a3 | b3 | c3\n| a1 | b1 | c1\n|===\n")]
    [InlineData(false, 2, "a2", "c2", "Intro.\n\n[cols=\"^2,3,1\"]\n|===\n| B | C | A\n\n| b1 | c1 | a1\n| b2 | c2 | a2\n| b3 | c3 | a3\n|===\n")]
    [InlineData(true, 1, "c3", "A", "Intro.\n\n| A   | B   | C   |\n| --- | :-: | --- |\n| a3  | b3  | c3  |\n| a1  | b1  | c1  |\n| a2  | b2  | c2  |\n")]
    [InlineData(true, 2, "C", "A", "Intro.\n\n| C   | A   | B   |\n| --- | --- | :-: |\n| c1  | a1  | b1  |\n| c2  | a2  | b2  |\n| c3  | a3  | b3  |\n")]
    public void RowsAndColumns_GoToTheLine(bool markdown, int handle, string dragged, string onto, string expected)
    {
        var (window, vm) = OpenPage(markdown ? Markdown : Adoc, markdown ? "doc.md" : "doc.adoc");
        var target = Text(window, onto);
        var after = string.CompareOrdinal(onto, dragged) > 0;
        Drag(window, HandleAt(window, dragged, handle), after ? target.BottomRight + new Point(40, 4) : target.TopLeft - new Point(4, 4));
        Assert.Equal(expected, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Escape_LeavesItWhereItWas_AndAClickOpensTheMenu()
    {
        var (window, vm) = OpenPage(Blocks);
        var last = Text(window, "Four.").Center;
        Drag(window, HandleAt(window, "One.", 0), last, drop: false);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.MouseUp(last, MouseButton.Left);
        PumpRender(window);
        Assert.Equal(Blocks, vm.SelectedDocument!.SourceText);

        var handle = HandleAt(window, "One.", 0).Center;
        window.MouseMove(handle);
        ContextMenu? opened = null;
        using (ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu))
        {
            window.MouseDown(handle, MouseButton.Left);
            window.MouseUp(handle, MouseButton.Left);
            Pump(window);
        }
        Assert.Contains(opened!.Items.OfType<MenuItem>(), i => i.Header as string == Strings.MenuDuplicateBlock);
    }

    /// <summary>A text open on the page is applied first; its block can be the one dragged.</summary>
    [AvaloniaFact]
    public void OpenText_IsKept()
    {
        var (window, vm) = OpenPage("One.\n\nTwo.\n");
        var p = Text(window, "Two.").Center;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
        window.KeyTextInput("!");
        Pump(window);
        window.MouseMove(p + new Point(0, 1));
        Pump(window);
        Drag(window, Handles(window)[0]!.Value, Text(window, "One.").TopLeft);
        Assert.Matches(@"^T.*!.*\n\nOne\.\n$", vm.SelectedDocument!.SourceText);
        Assert.Empty(Preview(window).GetVisualDescendants().OfType<TextEditor>());
    }

    /// <summary>What was typed is drawn while the mouse waits over the place: the block goes there, and no menu opens.</summary>
    [AvaloniaFact]
    public void ThePageDrawnDuringADrag_LeavesItADrag()
    {
        var render = new MockRenderService();
        var (window, vm) = Open("One.\n\nTwo.\n", EditorMode.Wysiwyg, render: render);
        var p = Text(window, "Two.").Center;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Pump(window);
        var drawn = new TaskCompletionSource();
        render.Held = drawn.Task;
        window.KeyTextInput("!");
        Pump(window);
        window.MouseMove(p + new Point(0, 1));
        Pump(window);
        var to = Text(window, "One.").TopLeft;
        Drag(window, Handles(window)[0]!.Value, to, drop: false);
        drawn.SetResult();
        PumpRender(window);
        window.MouseUp(to, MouseButton.Left);
        PumpRender(window);
        Assert.Matches(@"^T.*!.*\n\nOne\.\n$", vm.SelectedDocument!.SourceText);
    }
}
