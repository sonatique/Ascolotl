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
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The bar of the link the caret is in, on the page.</summary>
public sealed class LinkBarTests
{
    /// <summary>The text open on the page, the caret at the <c>|</c> of <paramref name="source"/>.</summary>
    private static (MainWindow Window, MainWindowViewModel Vm, TextEditor Editor) OpenAt(string source, bool markdown)
    {
        var at = source.IndexOf('|');
        var (window, vm) = Open(source.Remove(at, 1), EditorMode.Wysiwyg);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), markdown ? "doc.md" : "doc.adoc");
        vm.RequestRender(immediate: true);
        PumpRender(window);
        var text = Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && PageSpelling.ShownText(t).StartsWith("See", StringComparison.Ordinal));
        var p = text.TranslatePoint(new Point(2, 8), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
        var editor = Preview(window).GetVisualDescendants().OfType<TextEditor>().Single(e => !e.IsReadOnly);
        editor.CaretOffset = at;
        PumpRender(window);
        return (window, vm, editor);
    }

    private static List<Button> Tools(Window window) => [.. Preview(window).GetVisualDescendants().OfType<Button>()
        .Where(b => b.Classes.Contains("format-action") && b.IsEffectivelyVisible)];

    private static void Press(Window window, string name)
    {
        var button = Tools(window).Single(b => b.Content as string == name);
        var p = button.TranslatePoint(new Point(5, 5), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        PumpRender(window);
    }

    [AvaloniaTheory]
    [InlineData(false, "See https://example.org[the *red* c|at] there.", "See the *red* cat there.", 15)]
    [InlineData(false, "See link:https://example.org[the cat|^] there.", "See the cat there.", 11)]
    [InlineData(true, "See [the *red* c|at](https://example.org \"Tom\") there.", "See the *red* cat there.", 15)]
    [InlineData(true, "See [the| cat][tom] there.\n\n[tom]: https://example.org", "See the cat there.\n\n[tom]: https://example.org", 7)]
    public void Link_IsOpened_AndTakenOffItsWords(bool markdown, string source, string expected, int caret)
    {
        var (window, vm, editor) = OpenAt(source, markdown);
        var opened = new List<Uri>();
        Preview(window).LinkOpener = opened.Add;
        // Where it leads shows once: in the text at the caret, or in the bar.
        Assert.Equal(source.Contains("[tom] there"), Preview(window).GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "https://example.org"));
        Press(window, Strings.LinkOpen);
        Assert.Equal("https://example.org/", Assert.Single(opened).AbsoluteUri);

        Press(window, Strings.LinkRemove);
        Assert.Equal(expected, vm.SelectedDocument!.SourceText);
        Assert.Same(editor, Preview(window).GetVisualDescendants().OfType<TextEditor>().Single(e => !e.IsReadOnly)); // the text stays open
        Assert.Equal(caret, editor.CaretOffset);
        Assert.Empty(Tools(window));
    }

    [AvaloniaTheory]
    [InlineData(false, "See https://exam|ple.org there.", new[] { "open" })]                     // an address is a link by itself
    [InlineData(true, "See <https://exam|ple.org> there.", new[] { "open" })]
    [InlineData(false, "See xref:other.adoc[the ot|her one] there.", new string[0])]             // no link on the page: another document
    [InlineData(false, "See link:other.pdf[the ot|her one] there.", new[] { "remove" })]         // a file stays shut
    [InlineData(false, "See <<two,the se|cond>> there.\n\n[#two]\nTwo.", new[] { "open", "remove" })]
    [InlineData(false, "See <<tw|o>> there.\n\n[#two]\n.Second\nTwo.", new[] { "open" })]        // the words are the other's title
    [InlineData(false, "See| https://example.org[the cat] there.", new string[0])]
    [InlineData(false, "See that.footnote:[A no|te.]", new string[0])]
    public void Tools_AreThoseThatWork(bool markdown, string source, string[] expected)
    {
        var (window, _, _) = OpenAt(source, markdown);
        Assert.Equal(expected.Select(e => e == "open" ? Strings.LinkOpen : Strings.LinkRemove), Tools(window).Select(b => b.Content as string));
    }

    [AvaloniaFact]
    public void Menu_HasThem_ForTheKeyboard()
    {
        var (window, vm, editor) = OpenAt("See https://example.org[the c|at] there.", false);
        window.KeyPress(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        window.KeyRelease(Key.Apps, RawInputModifiers.None, PhysicalKey.ContextMenu, null);
        Pump(window);
        var items = CompletionController.For(editor)!.Menu!.Items.OfType<MenuItem>().ToList();
        Assert.Equal([Strings.LinkOpen, Strings.LinkRemove], items.Take(2).Select(i => i.Header as string));
        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        PumpRender(window);
        Assert.Equal("See the cat there.", vm.SelectedDocument!.SourceText);
    }
}
