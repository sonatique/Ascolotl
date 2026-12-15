using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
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

    private const string Titled = "---\nname: demo\n---\n\n# Title\n\nFirst.\n\nSecond.\n";

    private static (MainWindow Window, MainWindowViewModel Vm) OpenTitled()
    {
        var (window, vm) = OpenMarkdown(Titled);
        vm.ShowTitleAndToc = true;
        PumpRender(window);
        return (window, vm);
    }

    /// <summary>The menu a right-click on the text block opens.</summary>
    private static List<MenuItem> Menu(Window window, TextBlock on)
    {
        ContextMenu? opened = null;
        using (ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu))
        {
            var p = on.TranslatePoint(new Point(4, on.Bounds.Height / 2), window)!.Value;
            window.MouseDown(p, MouseButton.Right);
            window.MouseUp(p, MouseButton.Right);
            PumpRender(window);
        }
        return [.. opened!.Items.OfType<MenuItem>()];
    }

    private static MenuItem Item(IEnumerable<MenuItem> menu, string header) => menu.Single(i => i.Header as string == header);

    private static void Choose(Window window, MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        PumpRender(window);
    }

    [AvaloniaTheory]
    [InlineData("key")]
    [InlineData("insert below")]
    [InlineData("menu on the title")]
    public void ABlockPutAfterIt_GoesBelowTheTitle(string how)
    {
        var (window, vm) = OpenTitled();
        if (how == "key")
        {
            Preview(window).FocusPage();
            PumpRender(window);
            window.KeyPressQwerty(PhysicalKey.N, CommandModifier | RawInputModifiers.Shift);
            PumpRender(window);
        }
        else if (how == "insert below")
            Choose(window, Item(Item(Menu(window, Block(window)!), Strings.MenuInsertBelow).Items.OfType<MenuItem>(), Strings.InsertParagraph));
        else
            Choose(window, Item(Menu(window, Texts(window).Find(t => PageSpelling.ShownText(t) == "Title")!), Strings.InsertParagraph));

        Assert.StartsWith("---\nname: demo\n---\n\n# Title\n\nNew paragraph.\n\nFirst.", vm.SelectedDocument!.SourceText);
        Assert.Equal("Title", vm.SelectedDocument.RenderedDocument!.Title);
    }

    [AvaloniaFact]
    public void ABlockPutAfterIt_GoesRightBelow_WhenItSetsTheTitle()
    {
        var (window, vm) = OpenMarkdown("---\ntitle: Set\n---\n\n# Heading\n\nFirst.\n");
        Preview(window).FocusPage();
        PumpRender(window);
        window.KeyPressQwerty(PhysicalKey.N, CommandModifier | RawInputModifiers.Shift);
        PumpRender(window);
        Assert.StartsWith("---\ntitle: Set\n---\n\nNew paragraph.\n\n# Heading", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Paste_GoesBelowTheTitle()
    {
        var (window, vm) = OpenTitled();
        window.Clipboard!.SetTextAsync("Pasted.").GetAwaiter().GetResult();
        Preview(window).FocusPage();
        PumpRender(window);
        window.KeyPressQwerty(PhysicalKey.V, CommandModifier);
        PumpRender(window);
        Assert.StartsWith("---\nname: demo\n---\n\n# Title\n\nPasted.\n\nFirst.", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void NothingGoesAboveIt_FromAClickInTheMargin()
    {
        var (window, vm) = OpenTitled();
        var scroll = Preview(window).GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "PreviewScroll");
        var top = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, 1), window)!.Value;
        Assert.True(Block(window)!.TranslatePoint(default, window)!.Value.Y > top.Y);

        ContextMenu? opened = null;
        using (ContextMenu.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => opened = menu))
        {
            window.MouseDown(top, MouseButton.Right);
            window.MouseUp(top, MouseButton.Right);
            PumpRender(window);
        }
        Choose(window, Item(opened!.Items.OfType<MenuItem>(), Strings.InsertParagraph));
        Assert.StartsWith("---\nname: demo\n---\n\n# Title\n\nNew paragraph.", vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Menu_OffersOnlyWhatWorks()
    {
        var (window, _) = OpenTitled();
        var own = Menu(window, Block(window)!);
        Assert.False(Item(own, Strings.MenuMoveUp).IsEnabled);
        Assert.False(Item(own, Strings.MenuMoveDown).IsEnabled);
        Assert.False(Item(own, Strings.MenuDuplicateBlock).IsEnabled);
        Assert.DoesNotContain(own, i => i.Header as string == Strings.MenuInsertAbove);
    }

    [AvaloniaTheory]
    [InlineData("First.", false)]
    [InlineData("Second.", true)]
    public void MenuOfABlockBelow_MovesItUp_ButNotAboveTheFrontMatter(string on, bool up)
    {
        var (window, _) = OpenTitled();
        var menu = Menu(window, Texts(window).Find(t => PageSpelling.ShownText(t) == on)!);
        Assert.Equal(up, Item(menu, Strings.MenuMoveUp).IsEnabled);
        Assert.True(Item(menu, Strings.MenuDuplicateBlock).IsEnabled);
        Assert.Contains(menu, i => i.Header as string == Strings.MenuInsertAbove);
    }

    [AvaloniaFact]
    public void Duplicating_LeavesTheTextAlone()
    {
        var (window, vm) = OpenTitled();
        Preview(window).FocusPage();
        PumpRender(window);
        window.KeyPressQwerty(PhysicalKey.D, CommandModifier | RawInputModifiers.Alt);
        PumpRender(window);
        Assert.Equal(Titled, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void EditingTheBody_WithTheTitleShown_KeepsThePage()
    {
        var (window, vm) = OpenTitled();
        var before = Block(window);
        vm.SelectedDocument!.SourceText = Titled.Replace("Second.", "Second, edited.");
        PumpRender(window);
        Assert.Same(before, Block(window));
        var tops = new[] { "name: demo", "Title", "First.", "Second, edited." }
            .Select(s => Texts(window).Find(t => PageSpelling.ShownText(t) == s)!.TranslatePoint(default, window)!.Value.Y).ToList();
        Assert.Equal(tops.Order(), tops);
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
