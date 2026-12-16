using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Editing.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>An emoji typed by its name, as :smile:, or picked from the menu's list.</summary>
public sealed class EmojiTests
{
    private static (MainWindow Window, MainWindowViewModel Vm, TextEditor Editor) OpenAt(string text, string file, bool page)
    {
        var at = text.IndexOf('|');
        var (window, vm) = Open(text.Remove(at, 1), page ? EditorMode.Wysiwyg : EditorMode.Source);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        PumpRender(window);
        if (page)
        {
            Preview(window).FocusPage();
            PumpRender(window);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            PumpRender(window);
            return (window, vm, Preview(window).GetVisualDescendants().OfType<TextEditor>().Single(e => e.IsEffectivelyVisible));
        }
        var editor = window.GetVisualDescendants().OfType<SourceEditorView>().Single().Editor;
        editor.TextArea.Focus();
        editor.CaretOffset = at;
        Pump(window);
        return (window, vm, editor);
    }

    private static void Type(Window window, string text)
    {
        foreach (var c in text) window.KeyTextInput(c.ToString());
        Pump(window);
    }

    [AvaloniaTheory]
    [InlineData("doc.adoc", false, "Well done |now.\n", ":smi", true, "Well done 😄now.\n")]
    [InlineData("doc.adoc", false, "Well done |now.\n", ":smile: ", false, "Well done 😄 now.\n")]
    [InlineData("doc.adoc", false, "Well done |now.\n", ":+1:", false, "Well done 👍now.\n")]
    [InlineData("doc.adoc", false, "* |\n", ":rocket:", false, "* 🚀\n")]
    [InlineData("doc.adoc", false, "At |\n", "10:smile:", false, "At 10:smile:\n")]       // a colon of the text
    [InlineData("doc.adoc", false, "Well |\n", "image::ti", false, "Well image::ti\n")]
    [InlineData("doc.adoc", false, "Top.\n\n|\n", ":smile:", false, "Top.\n\n:smile:\n")] // an attribute
    [InlineData("doc.adoc", false, "Well |\n", ":nothing_of_it:", false, "Well :nothing_of_it:\n")]
    [InlineData("doc.md", false, "Top.\n\n|\n", ":smile:", false, "Top.\n\n😄\n")]
    [InlineData("doc.md", false, "Well |\n", ":hear", true, "Well ❤️\n")]
    [InlineData("doc.adoc", true, "|Done.\n", ":tada: ", false, "🎉 Done.\n")]              // no attribute in a paragraph of the page
    [InlineData("doc.md", true, "|Done.\n", ":tada: ", false, "🎉 Done.\n")]
    public void Name_BecomesTheEmoji(string file, bool page, string source, string typed, bool enter, string expected)
    {
        var (window, vm, editor) = OpenAt(source, file, page);
        if (page) editor.CaretOffset = 0;
        Type(window, typed);
        if (enter) window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        PumpRender(window);
        Assert.Equal(expected, vm.SelectedDocument!.SourceText);
    }

    [AvaloniaFact]
    public void Menu_ListsThem_AndTypingNarrowsThemDown()
    {
        var (window, vm, editor) = OpenAt("Well done|.\n", "doc.adoc", page: false);
        var menu = FormattingMenu.Open(CompletionController.For(editor)!, editor);
        var insert = menu.Items.OfType<MenuItem>().Single(i => i.Header as string == Strings.FormatInsertMenu);
        ((IEnumerable<Control>)insert.ItemsSource!).OfType<MenuItem>().Single(i => i.Header as string == Strings.InsertEmoji).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        Pump(window);
        Type(window, "bug");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(window);
        Assert.Equal("Well done🐛.\n", vm.SelectedDocument!.SourceText);
    }

    [Fact]
    public void List_HasEachNameOnce_TheUsualFirst()
    {
        Assert.Equal("smile", Emoji.All[0].Trigger);
        Assert.Equal(Emoji.All.Count, Emoji.All.Select(e => e.Trigger).Distinct().Count());
        Assert.All(Emoji.All, e => Assert.Equal(e.Snippet, Snippet.Parse(e.Snippet).Text));
        foreach (var name in (string[])["link", "calendar", "hammer_and_wrench", "-1"]) Assert.InRange(Emoji.All.ToList().FindIndex(e => e.Trigger == name), 0, 40);
    }
}
