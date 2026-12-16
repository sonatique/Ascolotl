using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Focus mode, which dims all but the paragraph at work, and typewriter mode, which keeps the caret's line in the middle.</summary>
public sealed class WritingModesTests
{
    private static readonly string Long = string.Join("\n\n", Enumerable.Range(1, 60).Select(i => $"Paragraph {i}.")) + "\n";

    private static (MainWindow Window, MainWindowViewModel Vm) OpenIn(EditorMode mode, string? text = null)
    {
        var (window, vm) = Open(text ?? Long, mode);
        PumpRender(window);
        return (window, vm);
    }

    private static void Press(Window window, Key key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPress(key, mods, PhysicalKey.None, null);
        PumpRender(window);
    }

    private static ScrollViewer Scroll(Window window) => Preview(window).GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PreviewScroll");
    private static TextEditor Source(Window window) => window.GetVisualDescendants().OfType<SourceEditorView>().Single().Editor;
    private static TextEditor OnPage(Window window) => Preview(window).GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible);

    /// <summary>The blocks of the page at full strength.</summary>
    private static List<string> Lit(Window window) => [.. Preview(window).GetVisualDescendants().OfType<Control>()
        .Where(c => c is TextBlock or TextEditor && c.IsEffectivelyVisible && c.GetSelfAndVisualAncestors().OfType<Control>().All(a => a.Opacity == 1) && c.FindAncestorOfType<ScrollViewer>() is { Name: "PreviewScroll" })
        .Select(c => c is TextEditor e ? e.Text.Trim() : PageSpelling.ShownText((TextBlock)c).Trim()).Where(t => t.StartsWith("Paragraph", StringComparison.Ordinal))];

    /// <summary>How far the caret's line is from the middle of its view, up or down.</summary>
    private static double FromMiddle(TextEditor editor, ScrollViewer scroll)
    {
        var view = editor.TextArea.TextView;
        return view.TranslatePoint(editor.TextArea.Caret.CalculateCaretRectangle().Center - view.ScrollOffset, scroll)!.Value.Y - scroll.Viewport.Height / 2;
    }

    [AvaloniaFact]
    public void FocusMode_OnThePage_DimsAllButTheBlockAtWork()
    {
        var (window, vm) = OpenIn(EditorMode.Wysiwyg);
        Assert.Equal(60, Lit(window).Count);
        Press(window, Key.J, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(vm.FocusMode);
        Preview(window).FocusPage();
        Press(window, Key.Down);
        Assert.Equal(["Paragraph 2."], Lit(window));
        Press(window, Key.Enter);
        Assert.Equal(["Paragraph 2."], Lit(window)); // open
        Press(window, Key.End);
        window.KeyTextInput("x");
        PumpRender(window);
        Assert.Equal(["Paragraph 2.x"], Lit(window)); // the page was drawn again
        Press(window, Key.Down);
        Assert.Equal(["Paragraph 3."], Lit(window));
        Press(window, Key.Escape);
        Press(window, Key.Down, RawInputModifiers.Shift);
        Assert.Equal(["Paragraph 3.", "Paragraph 4."], Lit(window)); // selected

        vm.EditorMode = EditorMode.Read;
        PumpRender(window);
        Assert.Equal(60, Lit(window).Count); // nothing is written there
        vm.EditorMode = EditorMode.Wysiwyg;
        PumpRender(window);
        Assert.NotEqual(60, Lit(window).Count);
        vm.ToggleFocusModeCommand.Execute(null);
        Pump(window);
        Assert.Equal(60, Lit(window).Count);
    }

    [AvaloniaFact]
    public void FocusMode_InSplit_LeavesThePageAlone_WhileTheSourceIsTyped()
    {
        var (window, vm) = OpenIn(EditorMode.Split);
        vm.FocusMode = true;
        Source(window).TextArea.Focus();
        PumpRender(window);
        Assert.Equal(60, Lit(window).Count);
        Preview(window).FocusPage();
        PumpRender(window);
        Assert.Single(Lit(window));
    }

    [AvaloniaFact]
    public void TypewriterMode_OnThePage_KeepsTheCaretInTheMiddle()
    {
        var (window, vm) = OpenIn(EditorMode.Wysiwyg);
        Press(window, Key.G, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.True(vm.TypewriterMode);
        Preview(window).FocusPage();
        Press(window, Key.End);
        Press(window, Key.Enter); // the last one, in the middle too
        Pump(window);
        Assert.InRange(FromMiddle(OnPage(window), Scroll(window)), -3, 3);
        for (var i = 0; i < 20; i++) Press(window, Key.Up);
        Assert.Equal("Paragraph 40.", OnPage(window).Text.Trim());
        Assert.InRange(FromMiddle(OnPage(window), Scroll(window)), -3, 3);
        window.KeyTextInput("x");
        Press(window, Key.Enter); // a new paragraph
        Assert.InRange(FromMiddle(OnPage(window), Scroll(window)), -3, 3);
    }

    [AvaloniaFact]
    public void TypewriterMode_AClick_DoesNotMoveThePage()
    {
        var (window, vm) = OpenIn(EditorMode.Wysiwyg);
        vm.TypewriterMode = true;
        Preview(window).FocusPage();
        Press(window, Key.Down);
        Scroll(window).Offset = new Vector(0, 300);
        PumpRender(window);
        var text = Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.TranslatePoint(default, Scroll(window)) is { Y: > 60 and < 120 });
        var at = text.TranslatePoint(new Point(10, 8), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        PumpRender(window);
        Assert.InRange(FromMiddle(OnPage(window), Scroll(window)), -1000, -60);
        Assert.InRange(Scroll(window).Offset.Y, 295, 305);
    }

    [AvaloniaFact]
    public void TypewriterMode_InTheSource_KeepsTheCaretInTheMiddle()
    {
        var (window, vm) = OpenIn(EditorMode.Source);
        vm.TypewriterMode = true;
        var editor = Source(window);
        var scroll = editor.GetVisualDescendants().OfType<ScrollViewer>().First();
        editor.TextArea.Focus();
        editor.CaretOffset = editor.Text.IndexOf("Paragraph 30.", StringComparison.Ordinal);
        Pump(window);
        Press(window, Key.Down);
        Assert.InRange(FromMiddle(editor, scroll), -3, 3);
        Press(window, Key.End, RawInputModifiers.Control);
        Assert.InRange(FromMiddle(editor, scroll), -3, 3); // the last line
        window.KeyTextInput("x");
        PumpRender(window);
        Assert.InRange(FromMiddle(editor, scroll), -3, 3);

        vm.TypewriterMode = false;
        Pump(window);
        Press(window, Key.End, RawInputModifiers.Control);
        Assert.True(FromMiddle(editor, scroll) > 50); // at the bottom again
    }

    /// <summary>What the veil leaves out of the lines shown.</summary>
    [AvaloniaTheory]
    [InlineData("One\nmore.\n\nTwo\nlines.\n\nThree.\n", "lines", 4, 5)]
    [InlineData("One\nmore.\n\nTwo\nlines.\n\nThree.\n", "One", 1, 2)]
    [InlineData("One\nmore.\n\nTwo\nlines.\n\nThree.", "Three", 7, 7)]
    [InlineData("One.\n\n\nTwo.\n", "\n\nTwo", 2, 2)] // an empty line alone
    public void FocusMode_InTheSource_LeavesTheParagraph(string text, string caret, int first, int last)
    {
        var (window, vm) = OpenIn(EditorMode.Source, text);
        vm.FocusMode = true;
        var editor = Source(window);
        editor.CaretOffset = text.IndexOf(caret, StringComparison.Ordinal);
        Pump(window);
        Assert.Equal((first, last), FocusRenderer.Paragraph(editor.Document, editor.TextArea.Caret.Line));
        Assert.Single(editor.TextArea.TextView.BackgroundRenderers.OfType<FocusRenderer>(), r => r.Layer == KnownLayer.Caret);
    }
}
