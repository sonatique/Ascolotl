using Ascolotl.Core.Editing;

namespace Ascolotl.Tests.Unit.Editing;

/// <summary>What Enter, Backspace and the formats make of one text of the page: « and » around it, | at the caret, and the caret after.</summary>
public sealed class PageTextEditingTests
{
    private static (string Text, int Start, int Caret, int End) Read(string marked)
    {
        var (start, caret, end) = (marked.IndexOf('«'), marked.IndexOf('|'), marked.IndexOf('»'));
        return (marked.Replace("«", "").Replace("|", "").Replace("»", ""), start, Math.Max(start, caret - 1), end - (caret < 0 ? 1 : 2));
    }

    private static string Shown((string Text, int At) made) => made.Text.Insert(made.At, "|");

    [Theory]
    [InlineData("* «one| two»", "* one\n* |two")]
    [InlineData("* «one|»\n* b", "* one\n* |New.\n* b")]
    [InlineData("* «|one»\n* b", "* |New.\n* one\n* b")]
    [InlineData(". «one|»", ". one\n. |New.")]
    [InlineData("** «one| two»\n*** c", "** one\n** |two\n*** c")] // what is in it goes with the second half
    [InlineData("* [x] «one| two»", "* [x] one\n* [ ] |two")]
    [InlineData("* [x] «|one»", "* [ ] |New.\n* [x] one")]
    [InlineData("* «one| two»\r\n* b\r\n", "* one\r\n* |two\r\n* b\r\n")]
    [InlineData("- «one\ntwo| three»", "- one\ntwo\n- |three")]
    public void SplitItem_AsciiDoc(string source, string expected) => SplitsTo(source, expected, markdown: false);

    [Theory]
    [InlineData("- «one| two»", "- one\n- |two")]
    [InlineData("1. «one|»", "1. one\n2. |New.")]
    [InlineData("9) «one| two»", "9) one\n10) |two")]
    [InlineData("> - [ ] «one| two»", "> - [ ] one\n> - [ ] |two")]
    [InlineData("- - «a| b»", "- - a\n  - |b")]
    [InlineData("- a\n  - «b| c»", "- a\n  - b\n  - |c")]
    public void SplitItem_Markdown(string source, string expected) => SplitsTo(source, expected, markdown: true);

    private static void SplitsTo(string source, string expected, bool markdown)
    {
        var (text, start, caret, end) = Read(source);
        Assert.Equal(expected, Shown(PageTextEditing.SplitItem(text, start, caret, end, markdown, "New.")!.Value));
    }

    [Theory]
    [InlineData("* a\n* «b»\n* c\n", false, "* a\n\n|b\n\n* c\n")]
    [InlineData("* «b»", false, "|b")]
    [InlineData("Text.\n\n* «b»\n\nEnd.", false, "Text.\n\n|b\n\nEnd.")]
    [InlineData("- a\n- [x] «b»\n- c", true, "- a\n\n|b\n\n- c")]
    [InlineData("> - a\n> - «b»\n> - c", true, "> - a\n>\n> |b\n>\n> - c")]
    [InlineData("* a\r\n* «b»\r\n* c", false, "* a\r\n\r\n|b\r\n\r\n* c")]
    public void ItemToParagraph(string source, bool markdown, string expected)
    {
        var (text, start, _, end) = Read(source);
        Assert.Equal(expected, Shown(PageTextEditing.ItemToParagraph(text, start, end, markdown, text[start..end])));
    }

    [Theory]
    [InlineData("> «one| two»", "> ", false, "> one\n>\n> |two")]
    [InlineData("> «one|»", "> ", false, "> one\n>\n> |New.")]
    [InlineData("> «|one»", "> ", false, "> |New.\n>\n> one")]
    [InlineData("- a\n\n  «one| two»", "  ", false, "- a\n\n  one\n\n  |two")]
    [InlineData("____\n«one| two»\n____", "", false, "____\none\n\n|two\n____")]
    [InlineData("* a\n+\n«one| two»", "", true, "* a\n+\none\n+\n|two")]
    public void SplitParagraph(string source, string prefix, bool attached, string expected)
    {
        var (text, start, caret, end) = Read(source);
        Assert.Equal(expected, Shown(PageTextEditing.SplitParagraph(text, start, caret, end, prefix, attached, "New.")));
    }

    [Theory]
    [InlineData("== «Head»\n\nText.", "|Head\n\nText.")]
    [InlineData("## «Head» ##\n\nText.", "|Head\n\nText.")]
    [InlineData("«Head»\n=====\n\nText.", "|Head\n\nText.")]
    [InlineData("«Head»\r\n-----\r\n", "|Head\r\n")]
    [InlineData("> ## «Head»", "> |Head")]
    public void HeadingToParagraph(string source, string expected)
    {
        var (text, start, _, end) = Read(source);
        Assert.Equal(expected, Shown(PageTextEditing.HeadingToParagraph(text, start, end)));
    }

    [Theory]
    [InlineData("== «He|ad»", false, null, 3, "=== He|ad")]
    [InlineData("=== «He|ad»", false, null, 3, "He|ad")] // its own level: a paragraph again
    [InlineData("=== «He|ad»", false, FormatCommand.Heading1, 0, "= He|ad")]
    [InlineData("## «He|ad» ##", true, null, 3, "### He|ad")]
    [InlineData("== «He|ad»", false, FormatCommand.BulletedList, 0, "* He|ad")]
    [InlineData("* a\n* «b|c»\n* d", false, null, 2, "* a\n\n== b|c\n\n* d")]
    [InlineData("- a\n- «b|c»", true, null, 2, "- a\n\n## b|c")]
    [InlineData("> «o|ne\n> two»", true, FormatCommand.BulletedList, 0, "> - o|ne\n> two")] // as a paragraph: the line the caret is on
    [InlineData("* a\n* «|»\n\nb", false, FormatCommand.HorizontalRule, 0, "* a\n\n'''|\n\nb")] // an item can't start with a block
    [InlineData("* a\n* «|»\n* b", false, FormatCommand.CodeBlock, 0, "* a\n\n[source]\n----\n|\n----\n\n* b")]
    [InlineData("* «one|»", false, FormatCommand.HorizontalRule, 0, "* one\n+\n'''|")]
    [InlineData("* «one|»", false, FormatCommand.CodeBlock, 0, "* one\n+\n[source]\n----\n|\n----")]
    public void Format(string source, bool markdown, FormatCommand? command, int level, string expected)
    {
        var (text, start, caret, end) = Read(source);
        var marker = text[..start].Split('\n')[^1].Trim();
        var heading = marker.Length > 0 && marker.All(c => c is '=' or '#') ? marker.Length : 0;
        var item = marker is "*" or "-";
        Assert.Equal(expected, Shown(PageTextEditing.Format(text, start, end, (caret, 0), heading, item, markdown, command, level)));
    }

    [Theory]
    [InlineData("* a\n* b", true, false, ". a\n. b")]
    [InlineData(". a\n. b", false, false, "* a\n* b")]
    [InlineData("* a\n.. c\n* b", true, false, ". a\n.. c\n. b")]
    [InlineData("* a\n. c\n.. d\n* b", true, false, ". a\n.. c\n... d\n. b")] // still in a
    [InlineData("* a\n** c\n* b", true, false, ". a\n** c\n. b")]
    [InlineData("9. a\n10. b", false, false, "* a\n* b")] // a written number is one mark, however long
    [InlineData("- a\n- b", true, false, ". a\n. b")]
    [InlineData("- a\n  more\n- b", true, true, "1. a\n   more\n2. b")]
    [InlineData("1. a\n   - c\n2. b", false, true, "- a\n  - c\n- b")]
    [InlineData("> - a\n>   more\n> - b", true, true, "> 1. a\n>    more\n> 2. b")]
    public void ChangeList(string text, bool numbered, bool markdown, string expected)
    {
        // a and b are the list's items, c and d are in a.
        int Start(char c) => text.IndexOf(" " + c, StringComparison.Ordinal) + 1;
        int[] nested = [.. "cd".Where(c => text.Contains(" " + c)).Select(Start)];
        var changes = PageTextEditing.ChangeList(text, [(Start('a'), text.LastIndexOf('\n')), (Start('b'), text.Length)], nested, [], numbered, markdown);
        Assert.Equal(expected, PageTextEditing.Apply(text, changes, 0).Text);
    }

    [Fact]
    public void ChangeList_InAListOfTheKindItBecomes_IsStillInIt()
    {
        var text = ". o\n* a\n* b\n. p";
        var changes = PageTextEditing.ChangeList(text, [(6, 7), (10, 11)], [], [2], numbered: true, markdown: false);
        Assert.Equal(". o\n.. a\n.. b\n. p", PageTextEditing.Apply(text, changes, 0).Text);
    }

    [Fact]
    public void ALineOfPrefixes_IsLeftOut()
    {
        Assert.Equal(["> ", ">  "], PageTextEditing.FurtherPrefix(1).Matches("a\n> b\n>  c").Select(m => m.Value));
        Assert.Equal(["> > "], PageTextEditing.FurtherPrefix(2).Matches("a\n> > b").Select(m => m.Value));
        Assert.Equal(["  "], PageTextEditing.FurtherPrefix(0).Matches("a\n  > b").Select(m => m.Value));
    }
}
