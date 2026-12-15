using Ascolotl.App.Views;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.ViewModels;
using Ascolotl.Export;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>Ctrl+V with formatted text on the clipboard, in the source and on the page.</summary>
public sealed class PastedFormatsTests
{
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private static readonly RawInputModifiers Command =
        OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    private const string Phrase = "<p>a <b>bold</b> word</p>";
    private const string List = "<ul><li>One</li><li>Two</li></ul>";

    private static void Copy(Window window, string html, string text)
    {
        var item = new DataTransferItem();
        item.SetText(text);
        item.Set(DataFormat.CreateBytesPlatformFormat(ClipboardHtml.PlatformFormat), ClipboardHtml.PlatformBytes(html));
        var transfer = new DataTransfer();
        transfer.Add(item);
        TopLevel.GetTopLevel(window)!.Clipboard!.SetDataAsync(transfer).GetAwaiter().GetResult();
    }

    private static void Paste(Window window, RawInputModifiers more = RawInputModifiers.None)
    {
        window.KeyPress(Key.V, Command | more, PhysicalKey.None, null);
        for (var i = 0; i < 5; i++) // converted on another thread
        {
            Thread.Sleep(30);
            Pump(window);
        }
    }

    private static (MainWindow Window, MainWindowViewModel Vm, TextEditor Editor) Source(string text, string file = "doc.adoc")
    {
        var (window, vm) = Open(text, EditorMode.Source);
        vm.SelectedDocument!.FilePath = Path.Combine(Path.GetTempPath(), file);
        Pump(window);
        var editor = window.GetVisualDescendants().OfType<SourceEditorView>().Single().Editor;
        editor.TextArea.Focus();
        return (window, vm, editor);
    }

    [AvaloniaTheory]
    [InlineData("See | here.", Phrase, "See a *bold* word| here.")]
    [InlineData("See [x] here.", Phrase, "See a *bold* word| here.")] // over the selection
    [InlineData("Above.|\nBelow.", List, "Above.\n\n* One\n* Two|\n\nBelow.")] // blocks stand on their own
    [InlineData("Above.\n\n|\n", List, "Above.\n\n* One\n* Two|\n")]
    [InlineData("|\n\nBelow.", List, "* One\n* Two|\n\nBelow.")]
    public void InTheSource_FormattedText_BecomesAsciiDoc(string before, string html, string after)
    {
        var (window, vm, editor) = Source(before.Replace("|", "").Replace("[", "").Replace("]", ""));
        if (before.IndexOf('[') is var from and >= 0) editor.Select(from, before.IndexOf(']') - from - 1);
        else editor.CaretOffset = before.IndexOf('|');
        Copy(window, html, "plain");

        Paste(window);
        Assert.Equal(after, editor.Text.Insert(editor.CaretOffset, "|"));
        Assert.Equal(0, editor.SelectionLength);
        Assert.Contains("Shift+V", vm.StatusText);

        editor.Undo(); // all of it at once
        Assert.Equal(before.Replace("|", "").Replace("[", "").Replace("]", ""), editor.Text);
    }

    [AvaloniaTheory]
    [InlineData("----\n|\n----\n")] // code
    [InlineData("|===\n!| a !\n|===\n", '!')] // a table's row
    [InlineData("[source,|]\n----\n----\n")]
    [InlineData("image::|[]\n")]
    [InlineData("Press `|`.\n")]
    public void WhereFormatsHaveNoPlace_TheTextIsPasted(string source, char caret = '|')
    {
        var at = caret == '!' ? source.LastIndexOf('!') - 1 : source.IndexOf(caret);
        var text = caret == '!' ? source.Replace("!", "") : source.Remove(at, 1);
        var (window, _, editor) = Source(text);
        editor.CaretOffset = at;
        Copy(window, Phrase, "plain");
        Paste(window);
        Assert.Equal(text.Insert(at, "plain"), editor.Text);
    }

    [AvaloniaFact]
    public void ThePlainText_IsOneKeyMore_AndAllAMarkdownDocumentTakes()
    {
        var (window, _, editor) = Source("Some");
        Copy(window, Phrase, "plain ");
        Paste(window, Shift);
        Assert.Equal("plain Some", editor.Text);

        (window, _, editor) = Source("Some", "doc.md");
        Copy(window, Phrase, "plain ");
        Paste(window);
        Assert.Equal("plain Some", editor.Text);
    }

    [AvaloniaFact]
    public void ARectangularSelection_TakesTheText_AndKeepsTheRestOfItsLines()
    {
        var (window, _, editor) = Source("abc\ndef\n");
        editor.TextArea.Selection = new RectangleSelection(editor.TextArea, new TextViewPosition(1, 1), new TextViewPosition(2, 2));
        Copy(window, Phrase, "X");
        Paste(window);
        Assert.Contains("bc\n", editor.Text);
        Assert.Contains("ef\n", editor.Text);
        Assert.DoesNotContain("bold", editor.Text);
    }

    [AvaloniaFact]
    public void TheMenu_PastesBothWays()
    {
        var (window, _, editor) = Source("x ");
        editor.CaretOffset = 2;
        Copy(window, Phrase, "plain");
        var assist = CompletionController.For(editor)!;
        MenuItem Item(string header) => FormattingMenu.Open(assist, editor).ItemsSource!.OfType<MenuItem>().Single(i => Equals(i.Header, header));

        Item(Strings.MenuPasteText).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Pump(window);
        Assert.Equal("x plain", editor.Text);
    }

    [AvaloniaFact]
    public void OnThePage_FormattedText_IsBlocksAfterTheBlock()
    {
        var (window, vm) = Open("One.\n\nTwo.\n", EditorMode.Wysiwyg);
        Copy(window, "<h2>New</h2><p>a <b>bold</b> word</p>", "plain");
        Preview(window).FocusPage();
        PumpRender(window);
        Paste(window);
        PumpRender(window);
        Assert.Equal("One.\n\n== New\n\na *bold* word\n\nTwo.\n", vm.SelectedDocument!.SourceText);

        vm.SelectedDocument.SourceText = "One.\n";
        PumpRender(window);
        Preview(window).FocusPage();
        PumpRender(window);
        Paste(window, Shift);
        PumpRender(window);
        Assert.Equal("One.\n\nplain", vm.SelectedDocument.SourceText.TrimEnd());

        vm.SelectedDocument.FilePath = Path.Combine(Path.GetTempPath(), "doc.md");
        vm.SelectedDocument.SourceText = "Two.\n";
        PumpRender(window);
        Preview(window).FocusPage();
        PumpRender(window);
        Paste(window);
        PumpRender(window);
        Assert.Equal("Two.\n\nplain", vm.SelectedDocument.SourceText.TrimEnd());
    }

    [AvaloniaFact]
    public void ABlockCopiedHere_PastesItsSource()
    {
        var (window, vm) = Open("[.lead]\nSome *bold* text{nbsp}here.\n", EditorMode.Wysiwyg);
        Preview(window).FocusPage();
        PumpRender(window);
        window.KeyPress(Key.C, Command, PhysicalKey.None, null);
        PumpRender(window);
        Paste(window);
        PumpRender(window);
        Assert.Equal("[.lead]\nSome *bold* text{nbsp}here.\n\n[.lead]\nSome *bold* text{nbsp}here.", vm.SelectedDocument!.SourceText.TrimEnd());
    }
}
