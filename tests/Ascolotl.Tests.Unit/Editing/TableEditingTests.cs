namespace Ascolotl.Tests.Unit.Editing;

using Ascolotl.Core.Editing;

/// <summary>Cases mark the caret with ‸; results mark where it ends up.</summary>
public sealed class TableEditingTests
{
    private static string? Run(TableOp op, bool markdown, string marked)
    {
        var caret = marked.IndexOf('‸');
        var text = marked.Remove(caret, 1);
        if (TableEditing.Apply(op, text, caret, markdown) is not { } edit) return null;
        var result = text[..edit.Start] + edit.Text + text[(edit.Start + edit.Length)..];
        return result.Insert(edit.Caret, "‸");
    }

    private const string Adoc = "[cols=\"1,1\"]\n|===\n| A | B\n\n| a1 | b1\n| a2 | b2\n|===\n";

    private static string AdocAt(string cell) => Adoc.Replace(cell, "‸" + cell);

    [Fact]
    public void AsciiDoc_RowBelow_PutsTheCaretInIt()
        => Assert.Equal("[cols=\"1,1\"]\n|===\n| A | B\n\n| a1 | b1\n| ‸|\n| a2 | b2\n|===\n",
            Run(TableOp.RowBelow, false, AdocAt("a1")));

    [Fact]
    public void AsciiDoc_RowAbove()
        => Assert.Equal("[cols=\"1,1\"]\n|===\n| A | B\n\n| a1 | b1\n| ‸|\n| a2 | b2\n|===\n",
            Run(TableOp.RowAbove, false, AdocAt("a2")));

    [Theory]
    [InlineData("|===\n| ‸A | B\n\n| a1 | b1\n|===\n")]
    [InlineData("[options=\"header\"]\n|===\n| ‸A | B\n| a1 | b1\n|===\n")]
    public void AsciiDoc_RowAbove_TheHeaderRow_IsRefused(string marked)
        => Assert.Null(Run(TableOp.RowAbove, false, marked));

    [Fact]
    public void AsciiDoc_ColumnRight_WidensTheColsAttribute()
        => Assert.Equal("[cols=\"1,1,1\"]\n|===\n| A | B |\n\n| a1 | b1 |‸\n| a2 | b2 |\n|===\n",
            Run(TableOp.ColumnRight, false, AdocAt("b1")));

    [Fact]
    public void AsciiDoc_DeleteColumn()
        => Assert.Equal("[cols=\"1\"]\n|===\n| ‸B\n\n| b1\n| b2\n|===\n",
            Run(TableOp.DeleteColumn, false, AdocAt("A")));

    [Fact]
    public void AsciiDoc_ColumnEdits_KeepTheOtherAttributes_AndTheColumnsSpecs()
    {
        const string table = "[%header,cols=\"1h,3\",frame=none]\n|===\n| A | B\n| a1 | b1\n|===\n";
        Assert.Equal("[%header,cols=\"3\",frame=none]\n|===\n| ‸B\n| b1\n|===\n",
            Run(TableOp.DeleteColumn, false, table.Replace("A", "‸A")));
        Assert.Equal("[%header,cols=\"1,1h,3\",frame=none]\n|===\n| ‸| A | B\n| | a1 | b1\n|===\n",
            Run(TableOp.ColumnLeft, false, table.Replace("A", "‸A")));
    }

    [Fact]
    public void AsciiDoc_DeleteRow_MovesUp()
        => Assert.Equal("[cols=\"1,1\"]\n|===\n| A | B\n\n| ‸a1 | b1\n|===\n",
            Run(TableOp.DeleteRow, false, AdocAt("a2")));

    [Fact]
    public void AsciiDoc_MergeRight_SpansTheCell()
        => Assert.Contains("2+|", Run(TableOp.MergeRight, false, AdocAt("a1")));

    [Fact]
    public void AsciiDoc_KeepsCrlf()
        => Assert.Equal("|===\r\n| a | b\r\n| ‸|\r\n|===",
            Run(TableOp.RowBelow, false, "|===\r\n| a‸ | b\r\n|==="));

    [Theory]
    [InlineData("Before.\n\n‸|===\n| a\n|===")]
    [InlineData("|===\n| a\n|===\n\nAfter‸.")]
    [InlineData("|===\n| a\n\n‸\n| b\n|===")]
    [InlineData("Intro.\n\n|===\n| a‸ | b")]
    [InlineData("Text with a | pipe‸.")]
    public void AsciiDoc_OutsideATableRow_DoesNothing(string marked)
    {
        Assert.Null(Run(TableOp.RowBelow, false, marked));
        var caret = marked.IndexOf('‸');
        Assert.False(TableEditing.IsInTable(marked.Remove(caret, 1), caret, markdown: false));
    }

    private const string Md = "Intro.\n\n| Name | Age |\n| --- | ---: |\n| Ada | 3 |\n\nAfter.";

    [Fact]
    public void Markdown_RowBelow_AlignsTheTable()
        => Assert.Equal("Intro.\n\n| Name | Age |\n| ---- | --: |\n| Ada  | 3   |\n| ‸     |     |\n\nAfter.",
            Run(TableOp.RowBelow, true, Md.Replace("Ada", "A‸da")));

    [Fact]
    public void Markdown_RowBelowTheHeader_IsTheFirstBodyRow()
        => Assert.Equal("Intro.\n\n| Name | Age |\n| ---- | --: |\n| ‸     |     |\n| Ada  | 3   |\n\nAfter.",
            Run(TableOp.RowBelow, true, Md.Replace("Name", "‸Name")));

    [Fact]
    public void Markdown_ColumnLeft_KeepsTheOtherAlignment()
        => Assert.Equal("Intro.\n\n| Name | ‸    | Age |\n| ---- | --- | --: |\n| Ada  |     | 3   |\n\nAfter.",
            Run(TableOp.ColumnLeft, true, Md.Replace("Age", "A‸ge")));

    [Fact]
    public void Markdown_TableInAListItem_StaysIndented()
        => Assert.Equal("- Item\n\n  | a   | b   |\n  | --- | --- |\n  | 1   | 2   |\n  | ‸    |     |\n",
            Run(TableOp.RowBelow, true, "- Item\n\n  | a | b |\n  |---|---|\n  | ‸1 | 2 |\n"));

    [Fact]
    public void Markdown_DeleteColumn()
        => Assert.Equal("Intro.\n\n| ‸Age |\n| --: |\n| 3   |\n\nAfter.",
            Run(TableOp.DeleteColumn, true, Md.Replace("Name", "Na‸me")));

    [Theory]
    [InlineData(TableOp.RowAbove)]
    [InlineData(TableOp.DeleteRow)]
    [InlineData(TableOp.MergeRight)]
    public void Markdown_RefusesWhatItCantDo(TableOp op)
        => Assert.Null(Run(op, true, Md.Replace("Name", "‸Name")));

    [Fact]
    public void Markdown_KeepsCellsPastTheHeader()
        => Assert.Contains("| x   |", Run(TableOp.RowBelow, true, "| a |\n| --- |\n| b‸ | x |"));

    [Fact]
    public void Markdown_PipeProseIsNotATable()
        => Assert.False(TableEditing.IsInTable("a | b\n\nc | d", 1, markdown: true));

    // ── Moving and sorting ────────────────────────────────────────────────

    private static string? Text(TableOp op, bool markdown, string marked) => Run(op, markdown, marked)?.Replace("‸", "");

    private const string Sortable = "[cols=\"1,3\"]\n|===\n| Name | Size\n\n| b | 10\n| a | 9\n| C | 100\n|===\n";

    [Fact]
    public void AsciiDoc_MoveRow_NotAcrossTheHeader()
    {
        Assert.Equal("[cols=\"1,1\"]\n|===\n| A | B\n\n| a2 | b2\n| a1 | b1\n|===\n", Text(TableOp.MoveRowUp, false, AdocAt("a2")));
        Assert.Null(Text(TableOp.MoveRowUp, false, AdocAt("a1"))); // the header (a blank line below it) stays first
    }

    [Fact]
    public void AsciiDoc_MoveColumn_TakesItsWidthAlong()
        => Assert.Equal("[cols=\"3,1\"]\n|===\n| Size | Name\n\n| 10 | b\n| 9 | a\n| 100 | C\n|===\n",
            Text(TableOp.MoveColumnRight, false, Sortable.Replace("| a |", "| ‸a |")));

    [Fact]
    public void AsciiDoc_Sort_NumbersByValue_TextCaseAside_HeaderFirst()
    {
        Assert.Equal("[cols=\"1,3\"]\n|===\n| Name | Size\n\n| a | 9\n| b | 10\n| C | 100\n|===\n",
            Text(TableOp.SortAscending, false, Sortable.Replace("| 9", "| ‸9")));
        Assert.Equal("[cols=\"1,3\"]\n|===\n| Name | Size\n\n| C | 100\n| b | 10\n| a | 9\n|===\n",
            Text(TableOp.SortDescending, false, Sortable.Replace("| a |", "| ‸a |")));
    }

    [Fact]
    public void AsciiDoc_MovingOrSortingMergedCells_IsRefused()
        => Assert.Null(Text(TableOp.SortAscending, false, "|===\n2+| ‸x\n| a | b\n|===\n"));

    [Fact]
    public void Markdown_MoveAndSort_KeepTheHeaderAndAlignment()
    {
        const string table = "| Name | Size |\n| :--- | ---: |\n| b | 10 |\n| a | 9 |\n";
        Assert.Equal("| Name | Size |\n| :--- | ---: |\n| a    | 9    |\n| b    | 10   |\n",
            Text(TableOp.MoveRowUp, true, table.Replace("| a", "| ‸a")));
        Assert.Null(Text(TableOp.MoveRowUp, true, table.Replace("| b", "| ‸b"))); // not above the header
        Assert.Equal("| Size | Name |\n| ---: | :--- |\n| 10   | b    |\n| 9    | a    |\n",
            Text(TableOp.MoveColumnLeft, true, table.Replace("| 9", "| ‸9")));
        Assert.Equal("| Name | Size |\n| :--- | ---: |\n| a    | 9    |\n| b    | 10   |\n",
            Text(TableOp.SortAscending, true, table.Replace("| 10", "| ‸10")));
    }

    /// <summary>The alignment goes into the column's spec, and a cell's own, which would win over it, goes.</summary>
    [Theory]
    [InlineData(TableOp.AlignCenter, "[cols=\"1,3\"]\n|===\n| a | ‸b\n>| c ^.^s| d\n|===", "[cols=\"1,^3\"]\n|===\n| a | ‸b\n>| c .^s| d\n|===")]
    [InlineData(TableOp.AlignRight, "[%header,cols=\"3*^.>2a\"]\n|===\n| a | ‸b | c\n|===", "[%header,cols=\"^.>2a,>.>2a,^.>2a\"]\n|===\n| a | ‸b | c\n|===")]
    [InlineData(TableOp.AlignLeft, "[cols=\">1,1\"]\n|===\n| ‸a | b\n|===", "[cols=\"1,1\"]\n|===\n| ‸a | b\n|===")]
    [InlineData(TableOp.AlignRight, "[cols=2,frame=none]\n|===\n| ‸a | b\n|===", "[cols=\">1,1\",frame=none]\n|===\n| ‸a | b\n|===")]
    [InlineData(TableOp.AlignCenter, ".Title\n|===\n| a | b\n\n| c | d‸\n|===", ".Title\n[cols=\"1,^1\"]\n|===\n| a | b\n\n| c | ‸d\n|===")]
    [InlineData(TableOp.AlignLeft, "|===\n^| ‸a | b\n|===", "|===\n| ‸a | b\n|===")]
    [InlineData(TableOp.AlignCenter, "|===\n.2+| a | b\n| ‸c\n|===", "[cols=\"1,^1\"]\n|===\n.2+| a | b\n| ‸c\n|===")]
    public void AsciiDoc_Align(TableOp op, string marked, string expected) => Assert.Equal(expected, Run(op, false, marked));

    [Theory]
    [InlineData(TableOp.AlignCenter, "| Name | Age |\n| ---- | --: |\n| Ada | ‸3 |", "| Name | Age |\n| ---- | :-: |\n| Ada | ‸3 |")]
    [InlineData(TableOp.AlignRight, "Name | Age\n-|-\nAd‸a | 3", "Name | Age\n-:|-\nAd‸a | 3")]
    [InlineData(TableOp.AlignLeft, "| ‸Name | Age |\r\n|:---:|---|\r\n| Ada | 3 |", "| ‸Name | Age |\r\n|-----|---|\r\n| Ada | 3 |")]
    public void Markdown_Align(TableOp op, string marked, string expected) => Assert.Equal(expected, Run(op, true, marked));

    [Fact]
    public void Markdown_Align_PastTheLastColumn_IsRefused() =>
        Assert.Null(Run(TableOp.AlignRight, true, "| a |\n| --- |\n| b | ‸x |"));

    [Theory]
    [InlineData(false, TableOp.MoveRowDown, 2, "[cols=\"1,3\"]\n|===\n| Name | Size\n\n| a | 9\n| C | 100\n| b | 10\n|===\n")]
    [InlineData(false, TableOp.MoveColumnRight, 1, "[cols=\"3,1\"]\n|===\n| Size | Name\n\n| 10 | b\n| 9 | a\n| 100 | C\n|===\n")]
    [InlineData(false, TableOp.MoveRowDown, 3, null)]
    [InlineData(true, TableOp.MoveRowDown, 1, "| Name | Size |\n| ---- | ---- |\n| a    | 9    |\n| b    | 10   |\n")]
    public void Apply_SoManyTimes(bool markdown, TableOp op, int times, string? expected)
    {
        var text = markdown ? "| Name | Size |\n| --- | --- |\n| b | 10 |\n| a | 9 |\n" : Sortable;
        var edit = TableEditing.Apply(op, text, text.IndexOf("| b", StringComparison.Ordinal) + 2, markdown, times);
        Assert.Equal(expected, edit is { } e ? text.Remove(e.Start, e.Length).Insert(e.Start, e.Text) : null);
        if (edit is { } made) Assert.StartsWith("b", expected![made.Caret..]);
    }

    [Theory]
    [InlineData("[cols=\"1,2,3\"]", 0, 2, "[cols=\"3,2,1\"]")]
    [InlineData("[cols=3]", 0, 1, "[cols=3]")]          // all alike: nothing to swap
    [InlineData("[cols=\"3*\"]", 0, 1, "[cols=\"3*\"]")]
    [InlineData("[cols=\"^1,2*\"]", 0, 2, "[cols=\"1,1,^1\"]")]
    public void SwapColsSpecs(string line, int a, int b, string expected)
        => Assert.Equal(expected, TableStructure.SwapColsSpecs(line, a, b));

    [Theory]
    [InlineData("[%noheader]")]
    [InlineData("[[http-headers]]")]
    [InlineData("[#headers]")]
    [InlineData("[[the-header]]\n\n")] // two blank lines above the table
    public void AsciiDoc_Sort_WhereNoOptionSaysHeader_SortsTheFirstRowToo(string above)
        => Assert.Equal($"{above}\n|===\n| a | 1\n| b | 2\n|===\n",
            Text(TableOp.SortAscending, false, $"{above}\n|===\n| b | 2\n| ‸a | 1\n|===\n"));

    [Theory]
    [InlineData("[%header]")]
    [InlineData("[options=\"header,footer\"]")]
    [InlineData("[%autowidth%header,cols=2]")]
    [InlineData("[opts=header]")]
    public void AsciiDoc_Sort_WithTheHeaderOption_KeepsTheFirstRow(string above)
        => Assert.Equal($"{above}\n|===\n| z | 9\n| a | 1\n| b | 2\n|===\n",
            Text(TableOp.SortAscending, false, $"{above}\n|===\n| z | 9\n| b | 2\n| ‸a | 1\n|===\n"));

    [Fact]
    public void AsciiDoc_ColsInSingleQuotes_AreRead()
        => Assert.Equal("[cols='1,2,1']\n|===\n| d | e | f\n| a | b | c\n|===\n",
            Text(TableOp.MoveRowUp, false, "[cols='1,2,1']\n|===\n| a | b | c\n| ‸d | e | f\n|===\n"));
}
