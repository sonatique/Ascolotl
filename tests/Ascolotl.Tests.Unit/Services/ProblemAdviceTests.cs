using AdocNet;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

public sealed class ProblemAdviceTests
{
    private static List<DocumentDiagnostic> Problems(string source) => DiagnosticMapper.Map(AdocParser.Parse(source).Diagnostics);

    private static DocumentDiagnostic SpanProblem(string source) => Problems(source).Single(p => p.Message.Contains("past the end"));

    // b counts on five rows; the rows it was written for are three, and its
    // count alone (four left) would be wrong: the cells after it moved.
    private const string Shifted = "Intro.\n\n|===\n| A | B | C\n\n.3+| a .5+| b | c\n| d\n| e\n| f | g | h\n|===\n";

    [Fact]
    public void SpanPastTheEnd_IsFixedToTheRowsThatLeaveTheTableWhole()
    {
        var problem = SpanProblem(Shifted);

        var fix = ProblemAdvice.Fix(problem, Shifted);

        Assert.NotNull(fix);
        Assert.Equal(".3+", fix.Replacement);
        Assert.Equal(string.Format(Strings.FixChangeSpan, ".5+", ".3+"), fix.Label);
        Assert.Empty(AdocParser.Parse(ProblemAdvice.Apply(Shifted, fix)).Diagnostics);
    }

    [Fact]
    public void SpanFarPastTheEnd_IsFixedToTheRowsLeft()
    {
        const string source = "|===\n| A | B\n\n.70+| a | b\n| c\n| d\n|===\n";

        var fix = ProblemAdvice.Fix(SpanProblem(source), source);

        Assert.NotNull(fix);
        Assert.Equal(".3+", fix.Replacement);
        Assert.Empty(AdocParser.Parse(ProblemAdvice.Apply(source, fix)).Diagnostics);
    }

    [Theory]
    [InlineData("|===\n| A | B\n\n.2+| a | b\n|===\n", "| a | b", "")]
    [InlineData("|===\n| A | B\n\n2.2+| a\n|===\n", "2+| a", "+")]
    public void SpanOverByAllButOneRow_IsRemoved(string source, string fixedLine, string replacement)
    {
        var fix = ProblemAdvice.Fix(SpanProblem(source), source);

        Assert.NotNull(fix);
        Assert.Equal(replacement, fix.Replacement);
        Assert.Equal(string.Format(Strings.FixRemoveSpan, ".2+"), fix.Label);
        Assert.Contains("\n" + fixedLine + "\n", ProblemAdvice.Apply(source, fix));
    }

    [Fact]
    public void SpanWithAlignmentAndStyle_KeepsThem()
    {
        const string source = "|===\n| A | B\n\n| a .3+^h| b\n| c\n|===\n";
        var fix = ProblemAdvice.Fix(SpanProblem(source), source);

        Assert.NotNull(fix);
        Assert.Contains("| a .2+^h| b", ProblemAdvice.Apply(source, fix));
    }

    private static DocumentDiagnostic IncompleteRow(string source) => Problems(source).Single(p => p.Message.Contains("incomplete row"));

    [Theory]
    [InlineData("Intro.\n\n|===\n| A | B | C\n\n| 1 | 2\n|===\n", "| 1 | 2 |", 1)]
    [InlineData("|===\n| A | B | C\n\n| 1  \n\n|===\n", "| 1 | |", 2)] // spaces at its end, a blank line before the end
    [InlineData("|===\n| A | B | C\n\n| 1\n| 2\n\nmore\n|===\n", "more |", 1)] // the last cell, two paragraphs
    public void IncompleteRow_GetsItsMissingCells_AtItsEnd(string source, string fixedLine, int missing)
    {
        var fix = ProblemAdvice.Fix(IncompleteRow(source), source);

        Assert.NotNull(fix);
        Assert.Equal(missing == 1 ? Strings.FixAddCell : string.Format(Strings.FixAddCells, missing), fix.Label);
        var fixedSource = ProblemAdvice.Apply(source, fix);
        Assert.Contains("\n" + fixedLine + "\n", fixedSource);
        Assert.Empty(AdocParser.Parse(fixedSource).Diagnostics);
    }

    [Fact]
    public void IncompleteRow_AfterALongSpan_HasNoFix_TheSpanIsFixedFirst()
    {
        Assert.Null(ProblemAdvice.Fix(IncompleteRow(Shifted), Shifted));
    }

    [Fact]
    public void IncompleteRow_FromBeforeAnEdit_ThatIsWholeNow_HasNoFix()
    {
        const string source = "|===\n| A | B | C\n\n| 1 | 2\n|===\n";
        var problem = IncompleteRow(source);

        Assert.Null(ProblemAdvice.Fix(problem, source.Replace("| 1 | 2\n", "| 1 | 2 | 3\n")));
        Assert.Null(ProblemAdvice.Fix(problem with { Line = 0 }, source)); // lines moved: it points at the table's start
    }

    [Theory]
    [InlineData("= T\n\nIntro.\n\n----\ncode\n\n== Next\n\nText.\n", "= T\n\nIntro.\n\n----\ncode\n----\n\n== Next\n\nText.\n", "Next")]
    [InlineData("Intro.\n\n```ruby\nputs 1\n", "Intro.\n\n```ruby\nputs 1\n```\n", null)]
    [InlineData("Intro.\n\n|===\n| a | b\n\n", "Intro.\n\n|===\n| a | b\n|===\n\n", null)] // after its last line, not after the blank ones
    [InlineData("Intro.\n\n////\ncomment", "Intro.\n\n////\ncomment\n////", null)] // no newline at the end
    [InlineData("Intro.\r\n\r\n====\r\nexample\r\n", "Intro.\r\n\r\n====\r\nexample\r\n====\r\n", null)] // the document's own newlines
    [InlineData(":stem:\n\nIntro.\n\n$$\nx\n", ":stem:\n\nIntro.\n\n$$\nx\n$$\n", null)]
    public void AnUnclosedBlock_IsClosed_BeforeTheNextSection_OrAtTheEnd(string source, string closed, string? before)
    {
        var problem = Problems(source).Single();

        var fix = ProblemAdvice.Fix(problem, source);

        Assert.NotNull(fix);
        Assert.Equal(closed, ProblemAdvice.Apply(source, fix));
        Assert.Equal(before is null ? Strings.FixCloseAtEnd : string.Format(Strings.FixCloseBefore, before), fix.Label);
        Assert.Empty(AdocParser.Parse(closed).Diagnostics);
    }

    [Fact]
    public void AnUnclosedBlock_ThatIsClosedNow_HasNoFix()
    {
        const string source = "Intro.\n\n----\ncode\n";
        var problem = Problems(source).Single();

        Assert.Null(ProblemAdvice.Fix(problem, source + "----\n"));
        Assert.Null(ProblemAdvice.Fix(problem with { Line = 0 }, source)); // lines moved: not its opening line
    }

    [Theory]
    [InlineData("Intro.\n\nendif::[]\nMore.\n", "Intro.\n\nMore.\n")]
    [InlineData("Intro.\r\n\r\nendif::x[]\r\nMore.\r\n", "Intro.\r\n\r\nMore.\r\n")]
    [InlineData("Intro.\n\nendif::[]", "Intro.\n\n")] // the last line
    public void AStrayEndif_IsRemoved_WithItsLine(string source, string removed)
    {
        var problem = Problems(source).Single();

        var fix = ProblemAdvice.Fix(problem, source);

        Assert.NotNull(fix);
        Assert.Equal(removed, ProblemAdvice.Apply(source, fix));
        Assert.Equal(string.Format(Strings.FixRemoveSpan, problem.Message.Contains("endif") ? source.Split('\n')[2].TrimEnd('\r') : ""), fix.Label);
        Assert.Empty(AdocParser.Parse(removed).Diagnostics);
    }

    [Fact]
    public void AnEndif_ThatClosesSomethingNow_HasNoFix()
    {
        const string source = "Intro.\n\nendif::[]\nMore.\n";
        var problem = Problems(source).Single();

        Assert.Null(ProblemAdvice.Fix(problem, "ifdef::x[]\nIntro.\nendif::[]\nMore.\n"));
    }

    [Fact]
    public void OtherProblems_HaveNoFix()
    {
        const string source = "Intro.\n\nfoo::bar[]\n";
        var problem = Problems(source).Single();

        Assert.Null(ProblemAdvice.Fix(problem, source));
        Assert.Null(ProblemAdvice.Fix(problem with { Line = -1 }, source));
    }

    [Fact]
    public void AProblemFromBeforeAnEdit_WhoseSpanFitsNow_HasNoFix()
    {
        var problem = SpanProblem(Shifted);
        var rowsAdded = Shifted.Replace("| f | g | h\n", "| f | g\n| i | j\n"); // b's five rows are there now

        Assert.Empty(Problems(rowsAdded));
        Assert.Null(ProblemAdvice.Fix(problem, rowsAdded));
    }

    [Fact]
    public void SpanProblem_ExplainsItself()
    {
        var problem = SpanProblem(Shifted);

        Assert.Equal(string.Format(Strings.HintRowSpanPastEnd, ".5+"), problem.Hint);
    }

    [Fact]
    public void IncompleteRowAfterALongSpan_AsksToFixTheSpanFirst()
    {
        var incomplete = Problems(Shifted).Single(p => p.Message.Contains("incomplete row"));
        var alone = Problems("|===\n| A | B | C\n\n| 1 | 2\n|===\n").Single();

        Assert.Equal(Strings.HintFixSpanFirst, incomplete.Hint);
        Assert.Equal(string.Format(Strings.HintRowMissingOneCell, 2, 3, 1), alone.Hint);
    }
}
