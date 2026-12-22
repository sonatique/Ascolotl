using System.Globalization;
using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>An edit that fixes a problem: on 0-based <paramref name="Line"/>, the text from
/// 1-based <paramref name="StartColumn"/> up to <paramref name="EndColumn"/> (not included)
/// becomes <paramref name="Replacement"/>. <paramref name="Label"/> says it on its button.</summary>
public sealed record ProblemFix(int Line, int StartColumn, int EndColumn, string Replacement, string Label);

/// <summary>Fixes for the problems where the right edit can be found and checked.</summary>
public static class ProblemAdvice
{
    // The spans tried for one cell, down from the rows it has.
    private const int MaxTries = 60;

    private static readonly Regex TableDelimiter = new(@"^[|!,:]={3,}\s*$");

    private static readonly Regex SectionTitle = new(@"^={1,6}[ \t]+\S");

    // The open problem's fix is asked for again at each parse and spelling pass: kept while the text it is found on is the same.
    private sealed record Found(DocumentDiagnostic Problem, string Text, ProblemFix? Fix);
    private static Found? _last;

    private static ProblemFix? Remembered(DocumentDiagnostic problem, string text, Func<ProblemFix?> find)
    {
        if (_last is { } known && known.Problem == problem && known.Text == text) return known.Fix;
        var fix = find();
        _last = new Found(problem, text, fix);
        return fix;
    }

    /// <summary>
    /// The fix for <paramref name="problem"/> in <paramref name="sourceText"/>, or null when none
    /// is certain enough. A table's incomplete last row gets its missing cells, empty, at its end,
    /// when that leaves the table whole; after a span past the end, the span is fixed first.
    /// A row span past the end of its table: its numbers are counted
    /// after the long span moved the cells, so the span the rows were written for is found by
    /// trying each shorter one on the table alone: the one that leaves the table with the fewest
    /// problems, and no more than it had, wins (the longest of equals).
    /// An unclosed block gets its closing line before the next section title, which a block
    /// cannot hold, or else at the end; a stray <c>endif::</c> is removed. Both are checked by
    /// parsing the document again: the problem must go, and no other come.
    /// </summary>
    public static ProblemFix? Fix(DocumentDiagnostic problem, string sourceText)
    {
        if (problem.IsUnanchored) return null;
        var lines = sourceText.Split('\n');
        if (problem.Line >= lines.Length) return null;
        if (DocumentDiagnostic.IncompleteRowCells.Match(problem.Message) is { Success: true } cells)
            return problem.FollowsLongSpan ? null : AddCells(problem.Line, lines,
                int.Parse(cells.Groups[1].Value, CultureInfo.InvariantCulture) - int.Parse(cells.Groups[2].Value, CultureInfo.InvariantCulture));
        switch (ParserMessages.KindOf(problem.Message))
        {
            case nameof(Strings.ParserUnclosedBlock) or nameof(Strings.ParserUnclosedFence) or nameof(Strings.ParserUnclosedStem)
                or nameof(Strings.ParserUnclosedTable) or nameof(Strings.ParserUnclosedComment):
                return Remembered(problem, sourceText, () => Checked(problem, sourceText, Close(problem.Line, sourceText, lines)));
            case nameof(Strings.ParserStrayEndif):
                return Remembered(problem, sourceText, () => Checked(problem, sourceText, RemoveEndif(problem.Line, lines)));
        }
        if (DocumentDiagnostic.SpanPastTheEnd.Match(problem.Message) is not { Success: true } match)
            return null;
        var spans = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        var line = lines[problem.Line].TrimEnd('\r');
        var written = $".{spans}+";
        var at = problem.StartColumn - 1;
        if (at < 0 || at + written.Length > line.Length || string.CompareOrdinal(line, at, written, 0, written.Length) != 0) return null;

        if (Table(lines, problem.Line) is not var (first, last)) return null;
        var table = lines[first..(last + 1)];
        return Remembered(problem, string.Join('\n', table), () => SpanFix(problem, table, problem.Line - first, line, at, spans));
    }

    /// <summary>The closing line of the block that opens on <paramref name="open"/>.</summary>
    private static ProblemFix? Close(int open, string text, string[] lines)
    {
        var opening = lines[open].Trim();
        var delimiter = opening.StartsWith("```", StringComparison.Ordinal) || opening.StartsWith("~~~", StringComparison.Ordinal)
            ? new string(opening[0], opening.TakeWhile(c => c == opening[0]).Count()) // a fence closes with its marks alone
            : opening;
        if (delimiter.Length < 2) return null;
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var title = Array.FindIndex(lines, open + 1, l => SectionTitle.IsMatch(l));
        var end = title >= 0 ? title : lines.Length;
        while (end > open + 1 && string.IsNullOrWhiteSpace(lines[end - 1])) end--; // after its last line, not the blank ones
        var label = title >= 0 ? string.Format(Strings.FixCloseBefore, Shortened(lines[title].Trim().TrimStart('=').Trim())) : Strings.FixCloseAtEnd;
        return end < lines.Length
            ? new ProblemFix(end, 1, 1, delimiter + newline, label)
            : new ProblemFix(end - 1, lines[^1].Length + 1, lines[^1].Length + 1, newline + delimiter, label);
    }

    private static string Shortened(string title) => title.Length <= 40 ? title : title[..39] + "…";

    /// <summary>The <c>endif::</c> line <paramref name="line"/>, removed with its newline.</summary>
    private static ProblemFix? RemoveEndif(int line, string[] lines)
    {
        var text = lines[line].Trim();
        if (!text.StartsWith("endif::", StringComparison.Ordinal)) return null;
        var withNewline = line < lines.Length - 1 ? 1 : 0;
        return new ProblemFix(line, 1, lines[line].Length + 1 + withNewline, "", string.Format(Strings.FixRemoveSpan, text));
    }

    /// <summary><paramref name="fix"/> when, the document parsed again with it, <paramref name="problem"/> is gone and no other came.</summary>
    // ponytail: two whole parses, again after each edit while the problem is open; fine at a book's size, move off the UI thread if a huge document lags.
    private static ProblemFix? Checked(DocumentDiagnostic problem, string text, ProblemFix? fix)
    {
        if (fix is null) return null;
        var kind = ParserMessages.KindOf(problem.Message);
        bool Has(IReadOnlyList<Diagnostic> found) =>
            found.Any(d => d.Range.Start.Line == problem.Line + 1 && ParserMessages.KindOf(d.Message) == kind);
        var before = AdocParser.Parse(text).Diagnostics;
        if (!Has(before)) return null; // a problem from before an edit: it is gone, or its line moved
        var after = AdocParser.Parse(Apply(text, fix)).Diagnostics;
        return Has(after) || after.Count >= before.Count ? null : fix;
    }

    private static ProblemFix? SpanFix(DocumentDiagnostic problem, string[] table, int row, string line, int at, int spans)
    {
        var written = $".{spans}+";
        int Problems(string spanText, out int runsPast)
        {
            var edited = (string[])table.Clone();
            edited[row] = line[..at] + spanText + line[(at + written.Length)..];
            var found = AdocParser.Parse(string.Join('\n', edited)).Diagnostics;
            runsPast = found.Where(d => d.Range.Start.Line == row + 1 && d.Range.Start.Column == problem.StartColumn)
                .Select(d => DocumentDiagnostic.SpanPastTheEnd.Match(d.Message)).FirstOrDefault(m => m.Success) is { } m
                ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            return found.Count;
        }

        var before = Problems(written, out var owed);
        if (owed == 0) return null; // a problem from before an edit: the span fits now
        // A shorter span frees cells, and the rows under it only fill up sooner: the table never gains a row,
        // so a span longer than the rows it has now still runs past the end. The tries start there.
        (int Rows, int Problems)? best = null;
        for (var rows = spans - owed; rows >= Math.Max(1, spans - owed - MaxTries + 1); rows--)
        {
            var count = Problems(SpanText(rows, line, at), out var stillOwed);
            if (stillOwed == 0 && count <= before && (best is null || count < best.Value.Problems))
                best = (rows, count);
        }
        if (best is not { Rows: var chosen }) return null;

        var replacement = SpanText(chosen, line, at);
        var label = chosen > 1 ? string.Format(Strings.FixChangeSpan, written, replacement) : string.Format(Strings.FixRemoveSpan, written);
        return new ProblemFix(problem.Line, problem.StartColumn, problem.StartColumn + written.Length, replacement, label);
    }

    /// <summary>The <paramref name="missing"/> cells of the table's last row, the one that starts on
    /// <paramref name="rowLine"/>, added after its last line; null unless that makes the row whole.</summary>
    private static ProblemFix? AddCells(int rowLine, string[] lines, int missing)
    {
        if (missing <= 0 || Table(lines, rowLine) is not var (first, last)) return null;
        var end = last - 1;
        while (end > rowLine && string.IsNullOrWhiteSpace(lines[end])) end--;
        if (end < rowLine) return null; // the line is the table's delimiter: lines moved since
        var line = lines[end].TrimEnd('\r');
        var kept = line.TrimEnd().Length;
        var cells = string.Concat(Enumerable.Repeat(" |", missing));

        var table = lines[first..(last + 1)];
        bool Incomplete(string[] rows, out int problems)
        {
            var found = AdocParser.Parse(string.Join('\n', rows)).Diagnostics;
            problems = found.Count;
            return found.Any(d => DocumentDiagnostic.IncompleteRowCells.IsMatch(d.Message));
        }
        if (!Incomplete(table, out var before)) return null; // a problem from before an edit: the row is whole now
        table[end - first] = line[..kept] + cells;
        if (Incomplete(table, out var after) || after >= before) return null;

        var label = missing == 1 ? Strings.FixAddCell : string.Format(Strings.FixAddCells, missing);
        return new ProblemFix(end, kept + 1, line.Length + 1, cells, label);
    }

    /// <summary><paramref name="sourceText"/> with <paramref name="fix"/> made.</summary>
    public static string Apply(string sourceText, ProblemFix fix)
    {
        var start = 0;
        for (var i = 0; i < fix.Line; i++)
            start = sourceText.IndexOf('\n', start) + 1;
        start += fix.StartColumn - 1;
        return sourceText.Remove(start, fix.EndColumn - fix.StartColumn).Insert(start, fix.Replacement);
    }

    // A span of one row is no span: ".1+" goes, and "2.1+" keeps its "2+".
    private static string SpanText(int rows, string line, int at) =>
        rows > 1 ? $".{rows}+" : at > 0 && char.IsAsciiDigit(line[at - 1]) ? "+" : "";

    /// <summary>The lines of the table around <paramref name="line"/>, from its block attribute
    /// lines to its closing delimiter; null when it is not inside a table.</summary>
    private static (int First, int Last)? Table(string[] lines, int line)
    {
        bool IsDelimiter(int i) => TableDelimiter.IsMatch(lines[i].TrimEnd('\r'));
        var open = line;
        while (open >= 0 && !IsDelimiter(open)) open--;
        var close = line;
        while (close < lines.Length && !IsDelimiter(close)) close++;
        if (open < 0 || close >= lines.Length) return null;
        while (open > 0 && lines[open - 1].TrimStart().StartsWith('[')) open--;
        return (open, close);
    }
}
