using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;

namespace Ascolotl.Tests.Unit.Ui;

using static PreviewEditingTests;

/// <summary>A Markdown file's front matter, shown at the top of the preview.</summary>
public sealed class FrontMatterTests
{
    private const string Skill = "---\nname: demo\ndescription: >\n  Use when: asked\n# note\ntags:\n  - one\n---\n\n# Title\n\nFirst.\n\nSecond.\n";

    private static (MainWindow Window, MainWindowViewModel Vm) OpenMarkdown(string text)
    {
        var (window, vm) = Open(text, EditorMode.Wysiwyg);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), "SKILL.md");
        vm.RequestRender(immediate: true);
        PumpRender(window);
        return (window, vm);
    }

    private static List<TextBlock> Texts(Window window) =>
        [.. Preview(window).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).Length > 0)];

    private static TextBlock? Block(Window window) => Texts(window).Find(t => PageSpelling.ShownText(t).StartsWith("name: ", StringComparison.Ordinal));

    [AvaloniaFact]
    public void Shows_AboveTheTitle_WithItsKeysColoured()
    {
        var (window, vm) = OpenMarkdown(Skill);
        vm.ShowTitleAndToc = true;
        PumpRender(window);
        var block = Block(window)!;
        var title = Texts(window).Find(t => PageSpelling.ShownText(t) == "Title")!;
        Assert.True(block.TranslatePoint(default, window)!.Value.Y < title.TranslatePoint(default, window)!.Value.Y);

        var runs = block.Inlines!.OfType<Run>().ToList();
        var key = ((ISolidColorBrush)runs[0].Foreground!).Color;
        var keys = runs.Where(r => (r.Foreground as ISolidColorBrush)?.Color == key).Select(r => r.Text);
        Assert.Equal(["name", "description", "tags"], keys); // not the folded text's "Use when:"
    }

    [AvaloniaFact]
    public void Click_OpensItsSource_AtTheClickedCharacter()
    {
        var (window, _) = OpenMarkdown(Skill);
        var block = Block(window)!;
        var rect = block.TextLayout.HitTestTextPosition("name: d".Length);
        var p = block.TranslatePoint(new Point(rect.X + 1, rect.Center.Y), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);

        var editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().Single();
        Assert.Equal(Skill[..(Skill.IndexOf("\n---\n", StringComparison.Ordinal) + 4)], editor.Text);
        Assert.Equal("---\nname: d".Length, editor.CaretOffset);
    }

    [AvaloniaFact]
    public void EditingTheBody_KeepsIt_AndEditingIt_ShowsTheChange()
    {
        var (window, vm) = OpenMarkdown(Skill);
        var before = Block(window);

        vm.SelectedDocument!.SourceText = Skill.Replace("Second.", "Second, edited.");
        PumpRender(window);
        Assert.Same(before, Block(window)); // the page patched, not built again
        Assert.Contains(Texts(window), t => PageSpelling.ShownText(t) == "Second, edited.");

        vm.SelectedDocument.SourceText = Skill.Replace("demo", "other");
        PumpRender(window);
        Assert.StartsWith("name: other", PageSpelling.ShownText(Block(window)!));

        vm.SelectedDocument.SourceText = "First.\n";
        PumpRender(window);
        Assert.Null(Block(window));
    }

    [AvaloniaFact]
    public void StaysTheFilesFirstLines_WhenABlockMoves()
    {
        var (window, vm) = OpenMarkdown("---\nname: demo\n---\n\nFirst.\n\nSecond.\n");
        Preview(window).FocusPage();
        PumpRender(window);
        window.KeyPressQwerty(PhysicalKey.ArrowDown, CommandModifier | RawInputModifiers.Shift);
        PumpRender(window);
        Assert.StartsWith("---\nname: demo\n---", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void PagePreview_LeavesItOut_AsThePdfDoes()
    {
        var (window, vm) = OpenMarkdown(Skill);
        vm.PagePreview = true;
        WaitForPages(window);
        Assert.Null(Block(window));
    }

    [Theory]
    [InlineData("# Title\n\nText\n")]
    [InlineData("---\nname: demo\n")]
    [InlineData("----\ncode\n----\n")]
    [InlineData("")]
    public void None_WithoutBothFences(string source) => Assert.Null(FrontMatterLayout.Of(source));

    [Fact]
    public void ReadsCrLf_AndADottedClosingFence()
    {
        var block = FrontMatterLayout.Of("---\r\ntitle: x\r\n...\r\nBody\r\n")!;
        Assert.Equal("title: x", block.Text);
        Assert.Equal(3, block.Source.End.Line);
        Assert.Equal(3, block.Source.End.Column);
    }

    private static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
}
