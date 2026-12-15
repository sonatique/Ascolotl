using AdocNet.Ast;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Editing;

/// <summary>Tab and Shift+Tab on list items, in AsciiDoc and Markdown.</summary>
public sealed class ListLevelsTests
{
    /// <summary>The text after the move, the caret's <c>|</c> (or the selection's <c>[</c> and <c>]</c>) taken out.</summary>
    private static string? Move(string source, bool back, bool markdown)
    {
        var (from, to) = source.Contains('|') ? (source.IndexOf('|'), source.IndexOf('|')) : (source.IndexOf('«'), source.IndexOf('»') - 1);
        var text = source.Replace("|", "").Replace("«", "").Replace("»", "");
        if (ListLevels.Move(text, from, to - from, back, markdown) is not { } edits) return null;
        foreach (var e in edits.Reverse()) text = text.Remove(e.Start, e.Length).Insert(e.Start, e.Text);
        return text;
    }

    [Theory]
    [InlineData("* a\n* b|", "* a\n** b")]
    [InlineData("* a\n* |", "* a\n** ")] // just begun
    [InlineData("* a\n* b|\n** c\n*** d\n* e", "* a\n** b\n*** c\n**** d\n* e")] // with what is in it
    [InlineData("* a\n** a1\n* b|", "* a\n** a1\n** b")]
    [InlineData("* a\n. a1\n* b|\n** c", "* a\n. a1\n. b\n** c")] // joins the list there, and is numbered as it is
    [InlineData(". a\n. b|", ". a\n.. b")]
    [InlineData("- a\n- b|", "- a\n** b")] // - has one level only
    [InlineData("* [ ] a\n* [x] b|", "* [ ] a\n** [x] b")]
    [InlineData("* a\n«* b\n* c»\n* d", "* a\n** b\n** c\n* d")]
    [InlineData("* a\n«* b\n»* c", "* a\n** b\n* c")] // the selection ends before c
    [InlineData("* a\n* b|\n. c", "* a\n** b\n... c")]
    [InlineData("* a|\n* b", "* a\n* b")] // nothing above to go under
    [InlineData("«* a\n* b»", "* a\n* b")]
    [InlineData("* a\n\n----\ncode\n----\n\n* b|\n* c", "* a\n\n----\ncode\n----\n\n* b\n* c")] // another list
    [InlineData("ifdef::none[]\nx\nendif::[]\n\n* a\n* b|", "ifdef::none[]\nx\nendif::[]\n\n* a\n** b")] // lines the parser leaves out
    [InlineData("====\n* a\n* b|\n====", "====\n* a\n** b\n====")]
    [InlineData(":x:\n\nifdef::x[* a]\n* b|\n* c", ":x:\n\nifdef::x[* a]\n* b\n* c")] // under an item that can't be told here
    [InlineData("* a\n* b\n\n[cols=1]\n!===\na! * c\n* d|\n!===", "* a\n* b\n\n[cols=1]\n!===\na! * c\n* d\n!===")]
    [InlineData(":x:\n\n* a\n* b|\nifdef::x[** c]\n* d", ":x:\n\n* a\n** b\nifdef::x[** c]\n* d")]
    [InlineData("* a\r\n* b|\r\n", "* a\r\n** b\r\n")]
    public void Tab_InAsciiDoc(string before, string after) => Assert.Equal(after, Move(before, back: false, markdown: false));

    [Theory]
    [InlineData("* a\n** b|", "* a\n* b")]
    [InlineData("* a\n** |", "* a\n* ")]
    [InlineData("* a\n** b|\n*** c\n** d", "* a\n* b\n** c\n** d")] // what follows it goes under it
    [InlineData("* a\n*** b|\n**** c\n*** d", "* a\n* b\n*** c\n*** d")]
    [InlineData("* a\n. b|\n.. c\n. d", "* a\n* b\n. c\n. d")]
    [InlineData("- a\n** b|", "- a\n- b")]
    [InlineData("* a|", "* a")]
    [InlineData("* a\n«** b\n** c»\n** d", "* a\n* b\n* c\n** d")]
    [InlineData("* a\n«** b\n* c»", "* a\n* b\n* c")]
    [InlineData("* a\n«. b\n** c»", "* a\n* b\n** c")] // c goes with b
    public void ShiftTab_InAsciiDoc(string before, string after) => Assert.Equal(after, Move(before, back: true, markdown: false));

    [Theory]
    [InlineData("- a\n- b|", "- a\n  - b")]
    [InlineData("- a\n- |", "- a\n  - ")]
    [InlineData("1. a\n2. b|\n3. c", "1. a\n   1. b\n3. c")]
    [InlineData("1. a\n   1. x\n   2. y\n2. b|", "1. a\n   1. x\n   2. y\n   3. b")]
    [InlineData("- a\n- b|\n  more\n\n  ```\n  code\n  ```\n  - c", "- a\n  - b\n    more\n\n    ```\n    code\n    ```\n    - c")]
    [InlineData("- a\n- b|\nflows on", "- a\n  - b\n  flows on")]
    [InlineData("> - a\n> - b|", "> - a\n>   - b")]
    [InlineData("- a\n\t- x\n- b|", "- a\n\t- x\n\t- b")] // indented as the list it joins
    [InlineData("- [ ] a\n- [x] b|", "- [ ] a\n  - [x] b")]
    [InlineData("- a\n  1. x\n- b|\n  - c", "- a\n  1. x\n  2. b\n     - c")] // a wider marker
    [InlineData("- a|", "- a")]
    [InlineData("- - a\n- b|", "- - a\n  - b")]
    [InlineData("---\ntitle: t\n---\n\n- a\n- b|", "---\ntitle: t\n---\n\n- a\n  - b")]
    [InlineData("- a\r\n- b|\r\n\r\n  more\r\n", "- a\r\n  - b\r\n\r\n    more\r\n")]
    public void Tab_InMarkdown(string before, string after) => Assert.Equal(after, Move(before, back: false, markdown: true));

    [Theory]
    [InlineData("- a\n  - b|\n    more\n    - c", "- a\n- b\n  more\n  - c")]
    [InlineData("- a\n  - |", "- a\n- ")]
    [InlineData("1. a\n   - b|\n   - c", "1. a\n2. b\n   - c")]
    [InlineData("- a\n  1. b|\n  2. c", "- a\n- b\n  1. c")] // a list that starts at 2 can't follow text
    [InlineData("9. a\n   - b|\n   - c\n     more", "9. a\n10. b\n    - c\n      more")] // far enough in for the wider marker
    [InlineData("- a\n\t- b|\n\t\t- c", "- a\n- b\n\t- c")]
    [InlineData("> - a\n>   - b|", "> - a\n> - b")]
    [InlineData("- a\n\n  > - b|", "- a\n\n  > - b")] // a list of its own, in a's quote
    public void ShiftTab_InMarkdown(string before, string after) => Assert.Equal(after, Move(before, back: true, markdown: true));

    [Theory]
    [InlineData("Plain te|xt", false)]
    [InlineData("----\n* co|de\n----", false)]
    [InlineData("* a\nflows o|n", false)]
    [InlineData("*bold|* text", false)]
    [InlineData("```\n- co|de\n```", true)]
    [InlineData("**bo|ld**", true)]
    public void OffAnItem_TabKeepsItsOtherUses(string source, bool markdown) => Assert.Null(Move(source, back: false, markdown));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhateverTheList_TheItemMoves_AndOnlyIt(bool markdown)
    {
        var random = new Random(7);
        for (var run = 0; run < 400; run++)
        {
            // Items by level, each list of one kind.
            var levels = new List<int> { 0 };
            while (levels.Count < 9) levels.Add(random.Next(levels[^1] + 2));
            var kinds = new bool[10];
            var indents = new int[11];
            var lines = levels.Select((level, i) =>
            {
                if (i == 0 || level > levels[i - 1]) kinds[level] = random.Next(3) == 0;
                var marker = !markdown ? new string(kinds[level] ? '.' : '*', level + 1) : kinds[level] ? "1." : "-";
                indents[level + 1] = indents[level] + marker.Length + 1;
                return (markdown ? new string(' ', indents[level]) : "") + marker + " i" + i;
            }).ToList();
            var text = string.Join('\n', lines);
            Assert.Equal(levels, Levels(text, markdown));

            var (at, back) = (random.Next(levels.Count), random.Next(2) == 0);
            var end = at + 1;
            while (end < levels.Count && levels[end] > levels[at]) end++;
            var moves = back ? levels[at] > 0 : levels.Take(at).Reverse().TakeWhile(l => l >= levels[at]).Contains(levels[at]);
            var expected = levels.Select((l, i) => moves && i >= at && i < end ? l + (back ? -1 : 1) : l);

            var moved = Move(string.Join('\n', lines.Select((l, i) => i == at ? l + "|" : l)), back, markdown)!;
            Assert.True(expected.SequenceEqual(Levels(moved, markdown)), $"{(back ? "back" : "in")} i{at}\n{text}\n\n{moved}");
        }
    }

    private static List<int> Levels(string text, bool markdown)
    {
        var levels = new SortedDictionary<int, int>();
        void Walk(AstNode node, int level)
        {
            if (node is ListItemNode item) levels.Add(item.Source.Start.Line, level++);
            foreach (var child in node.Children) Walk(child, level);
        }
        Walk(DocumentParser.Parse(text, markdown, null).Document, 0);
        return [.. levels.Values];
    }
}
