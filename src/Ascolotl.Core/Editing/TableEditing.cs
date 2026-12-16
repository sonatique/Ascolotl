using AdocNet.Importers.Editing;

namespace Ascolotl.Core.Editing;

/// <summary>A structural edit of the table at the caret.</summary>
public enum TableOp
{
    RowAbove,
    RowBelow,
    ColumnLeft,
    ColumnRight,
    DeleteRow,
    DeleteColumn,
    MergeRight,
    MergeDown,
    SplitCell,
    AlignLeft,
    AlignCenter,
    AlignRight,
    MoveRowUp,
    MoveRowDown,
    MoveColumnLeft,
    MoveColumnRight,
    SortAscending,
    SortDescending,
}

/// <summary>Replace <see cref="Length"/> characters at <see cref="Start"/> with
/// <see cref="Text"/>, then put the caret at <see cref="Caret"/> (in the new text).</summary>
public readonly record struct TableEdit(int Start, int Length, string Text, int Caret);

/// <summary>
/// Row and column edits of the table around a caret in source text: AsciiDoc
/// <c>|===</c> tables through <see cref="TableGrid"/> (spans included), and
/// Markdown pipe tables, which have no merged cells and whose grammar AdocNet
/// owns (<see cref="MarkdownTableEditing"/>). The caret ends up in the cell the
/// edit made or kept.
/// </summary>
public static class TableEditing
{
    /// <summary>Markdown tables can't merge cells.</summary>
    public static bool Supports(TableOp op, bool markdown)
        => !markdown || op is not (TableOp.MergeRight or TableOp.MergeDown or TableOp.SplitCell);

    /// <summary>How sorted cells follow each other: numbers by value and before text, text as the
    /// reader's language sorts it, case aside. AdocNet's, so Markdown and AsciiDoc tables sort alike.</summary>
    public static readonly IComparer<string> SortOrder = MarkdownTableEditing.SortOrder;

    /// <summary>The caret is on a row of a table.</summary>
    public static bool IsInTable(string text, int caret, bool markdown)
    {
        if (markdown) return MarkdownTableEditing.IsInTable(text, caret);
        return IsInsideAsciiDocTable(text, caret);
    }

    /// <summary>True on a row of a table that has its closing fence below: the kind <see cref="Apply"/> can edit.</summary>
    private static bool IsInsideAsciiDocTable(string text, int caret)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var lineStart = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        var lineEnd = text.IndexOf('\n', caret);
        if (lineEnd < 0) lineEnd = text.Length;

        var line = text.AsSpan(lineStart, lineEnd - lineStart).Trim();
        if (line.IsEmpty || !Assist.AsciiDocContextAnalyzer.IsInsideTable(text, caret))
            return false;

        for (var pos = lineEnd + 1; pos < text.Length;)
        {
            var end = text.IndexOf('\n', pos);
            if (end < 0) end = text.Length;
            if (Assist.AsciiDocContextAnalyzer.IsTableFence(text.AsSpan(pos, end - pos).Trim()))
                return true;
            pos = end + 1;
        }
        return false;
    }

    /// <summary>The edit, or null when the caret isn't on a table row, the table's
    /// layout can't be edited this way, or the edit isn't possible (e.g. deleting
    /// the only column).</summary>
    public static TableEdit? Apply(TableOp op, string text, int caret, bool markdown)
    {
        if (!Supports(op, markdown)) return null;
        if (markdown && Alignment(op) is { } align) return AlignMarkdown(align, text, caret);
        if (markdown)
            return MarkdownTableEditing.Apply(MarkdownOp(op), text, caret) is { } edit
                ? new TableEdit(edit.Start, edit.Length, edit.Text, edit.Caret)
                : null;
        var lines = new Lines(text);
        var line = lines.IndexOf(caret);
        var column = caret - lines.Start(line);
        return ApplyAsciiDoc(op, lines, line, column);
    }

    /// <summary>The edit made so many times over, as one: a row moved by three, say. Null when it can't be, not even in part.</summary>
    public static TableEdit? Apply(TableOp op, string text, int caret, bool markdown, int times)
    {
        TableEdit? all = null;
        for (var i = 0; i < times; i++)
        {
            if (Apply(op, text, caret, markdown) is not { } edit) return null;
            // Each writes the same table back, at the same place: the last one is all of them.
            text = text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);
            all = edit with { Length = all?.Length ?? edit.Length };
            caret = edit.Caret;
        }
        return all;
    }

    /// <summary>AsciiDoc's mark for an alignment; left is what a column without one has.</summary>
    private static string? Alignment(TableOp op) => op switch
    {
        TableOp.AlignLeft => "",
        TableOp.AlignCenter => "^",
        TableOp.AlignRight => ">",
        _ => null,
    };

    /// <summary>The alignment in the row of dashes under a Markdown table's header, which AdocNet's edits keep but don't change.</summary>
    private static TableEdit? AlignMarkdown(string align, string text, int caret)
    {
        if (!MarkdownTableEditing.IsInTable(text, caret)) return null;
        var lines = new Lines(text);
        var line = lines.IndexOf(caret);
        var dashes = line;
        while (dashes > 0 && lines[dashes - 1].Contains('|')) dashes--;
        dashes++; // below the header

        static int Leading(string row) => row.TrimStart().StartsWith('|') ? 1 : 0;
        var cell = Math.Max(0, Pipes(lines[line]).Count(p => p < caret - lines.Start(line)) - Leading(lines[line]));
        List<int> edges = [.. Pipes(lines[dashes]), lines[dashes].Length];
        if (Leading(lines[dashes]) == 0) edges.Insert(0, -1);
        if (cell + 1 >= edges.Count) return null;
        var was = lines[dashes][(edges[cell] + 1)..edges[cell + 1]];
        if (was.Trim().Length == 0) return null; // a click past the last column
        var (left, right) = (align == "^" ? ":" : "", align.Length > 0 ? ":" : "");
        var now = left + new string('-', Math.Max(1, was.Trim().Length - left.Length - right.Length)) + right;
        var start = lines.Start(dashes) + edges[cell] + 1 + was.Length - was.TrimStart().Length;
        return new TableEdit(start, was.Trim().Length, now, caret > start ? caret + now.Length - was.Trim().Length : caret);
    }

    /// <summary>The same edit in AdocNet's vocabulary; the merged-cell ops have no Markdown form.</summary>
    private static MarkdownTableOp MarkdownOp(TableOp op) => op switch
    {
        TableOp.RowAbove => MarkdownTableOp.RowAbove,
        TableOp.RowBelow => MarkdownTableOp.RowBelow,
        TableOp.ColumnLeft => MarkdownTableOp.ColumnLeft,
        TableOp.ColumnRight => MarkdownTableOp.ColumnRight,
        TableOp.DeleteRow => MarkdownTableOp.DeleteRow,
        TableOp.DeleteColumn => MarkdownTableOp.DeleteColumn,
        TableOp.MoveRowUp => MarkdownTableOp.MoveRowUp,
        TableOp.MoveRowDown => MarkdownTableOp.MoveRowDown,
        TableOp.MoveColumnLeft => MarkdownTableOp.MoveColumnLeft,
        TableOp.MoveColumnRight => MarkdownTableOp.MoveColumnRight,
        TableOp.SortAscending => MarkdownTableOp.SortAscending,
        TableOp.SortDescending => MarkdownTableOp.SortDescending,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "Markdown tables have no merged cells."),
    };

    // ── AsciiDoc ──────────────────────────────────────────────────────────

    /// <summary>The fences around a body line: an odd number of fences above means it's inside.</summary>
    private static (int Open, int Close)? AsciiDocTable(Lines lines, int line)
    {
        if (lines[line].Trim().Length == 0) return null;
        int open = -1, fences = 0;
        for (var i = 0; i < line; i++)
            if (Assist.AsciiDocContextAnalyzer.IsTableFence(lines[i].Trim())) { fences++; open = i; }
        if (fences % 2 == 0 || Assist.AsciiDocContextAnalyzer.IsTableFence(lines[line].Trim())) return null;
        for (var i = line + 1; i < lines.Count; i++)
            if (Assist.AsciiDocContextAnalyzer.IsTableFence(lines[i].Trim())) return (open, i);
        return null;
    }

    private static TableEdit? ApplyAsciiDoc(TableOp op, Lines lines, int line, int column)
    {
        if (AsciiDocTable(lines, line) is not var (open, close)) return null;
        var body = Enumerable.Range(open + 1, close - open - 1).Select(i => lines[i]).ToList();

        // A [cols=…] line just above the fence sets the width and follows column edits.
        int? colsLine = null;
        for (var i = open - 1; i >= Math.Max(0, open - 3) && lines[i].Trim().Length > 0; i--)
            if (TableStructure.DeclaresCols(lines[i])) { colsLine = i; break; }

        var grid = TableGrid.Parse(body, colsLine is int cl ? ColsCount(lines[cl]) : null);
        if (grid is null) return null;

        var row = body.Take(line - open - 1).Count(l => l.Trim().Length > 0);
        var pipes = Pipes(lines[line]);
        var cell = Math.Clamp(pipes.Count(p => p < column) - 1, 0, grid.Rows[row].Count - 1);
        // options="header" or %header in the attribute lines above: row 0 stays first.
        var header = Enumerable.Range(Math.Max(0, open - 3), open - Math.Max(0, open - 3))
            .Any(i => lines[i].TrimStart().StartsWith('[') && lines[i].Contains("header", StringComparison.Ordinal));

        var (done, colDelta, toRow, toCell) = op switch
        {
            TableOp.MoveRowUp => (grid.MoveRow(row, -1, header), 0, row - 1, cell),
            TableOp.MoveRowDown => (grid.MoveRow(row, +1, header), 0, row + 1, cell),
            TableOp.MoveColumnLeft => (grid.MoveColumn(row, cell, -1), 0, row, cell - 1),
            TableOp.MoveColumnRight => (grid.MoveColumn(row, cell, +1), 0, row, cell + 1),
            TableOp.SortAscending => (grid.SortRows(row, cell, descending: false, header), 0, row, cell),
            TableOp.SortDescending => (grid.SortRows(row, cell, descending: true, header), 0, row, cell),
            TableOp.RowAbove => (grid.InsertRow(row, below: false, header), 0, row, 0),
            TableOp.RowBelow => (grid.InsertRow(row, below: true), 0, row + 1, 0),
            TableOp.DeleteRow => (grid.DeleteRow(row), 0, Math.Max(0, row - 1), 0),
            TableOp.ColumnLeft => (grid.InsertColumn(row, cell, right: false), 1, row, cell),
            TableOp.ColumnRight => (grid.InsertColumn(row, cell, right: true), 1, row, cell + 1),
            TableOp.DeleteColumn => (grid.DeleteColumn(row, cell), -1, row, Math.Max(0, cell - 1)),
            TableOp.MergeRight => (grid.MergeRight(row, cell), 0, row, cell),
            TableOp.MergeDown => (grid.MergeDown(row, cell), 0, row, cell),
            TableOp.AlignLeft or TableOp.AlignCenter or TableOp.AlignRight => (grid.AlignAsColumn(row, cell), 0, row, cell),
            _ => (grid.Split(row, cell), 0, row, cell),
        };
        if (!done) return null;

        var first = colsLine ?? open;
        var newLines = new List<string>();
        for (var i = first; i <= open; i++)
            newLines.Add(i != colsLine ? lines[i]
                : colDelta != 0 ? TableStructure.AdjustColsAttribute(lines[i], grid.EditedColumn, colDelta) ?? lines[i]
                : op is TableOp.MoveColumnLeft or TableOp.MoveColumnRight ? TableStructure.SwapColsSpecs(lines[i], cell, toCell)
                : Alignment(op) is { } align ? TableStructure.AlignColsSpec(lines[i], grid.EditedColumn, align)
                : lines[i]);
        if (colsLine is null && Alignment(op) is { Length: > 0 } added)
            newLines.Insert(0, TableStructure.AlignColsSpec($"[cols={grid.ColumnCount}]", grid.EditedColumn, added));
        var bodyAt = newLines.Count;
        newLines.AddRange(grid.ToLines());
        newLines.Add(lines[close]);

        // The caret goes to the target row's cell, in the rows written back.
        var target = bodyAt;
        for (var seen = -1; target < newLines.Count - 1; target++)
            if (newLines[target].Trim().Length > 0 && ++seen == Math.Min(toRow, grid.Rows.Count - 1)) break;
        return Replace(lines, first, close, newLines, target, CellContent(newLines[target], toCell));
    }

    /// <summary>Columns a <c>[cols=…]</c> line declares (<c>3</c>, <c>"1,2,1"</c>, <c>"3*"</c>).</summary>
    private static int? ColsCount(string line)
    {
        var at = line.IndexOf("cols=", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var value = line[(at + 5)..];
        // Quoted: up to the closing quote; bare: up to the next , or ].
        value = value.StartsWith('"') ? value[1..Math.Max(1, value.IndexOf('"', 1))]
            : value[..Math.Max(0, value.IndexOfAny([',', ']']))];
        var spec = value.Split(',');
        if (spec.Length == 1 && int.TryParse(spec[0].Trim(), out var n)) return n;
        var count = 0;
        foreach (var s in spec)
        {
            var star = s.IndexOf('*');
            count += star > 0 && int.TryParse(s[..star].Trim(), out var times) ? times : 1;
        }
        return count > 0 ? count : null;
    }

    // ── Shared ────────────────────────────────────────────────────────────

    private static List<int> Pipes(string line)
    {
        var pipes = new List<int>();
        for (var i = 0; i < line.Length; i++)
            if (line[i] == '|' && (i == 0 || line[i - 1] != '\\')) pipes.Add(i);
        return pipes;
    }

    /// <summary>Where cell <paramref name="cell"/>'s text starts in an AsciiDoc row line.</summary>
    private static int CellContent(string line, int cell)
    {
        var pipes = Pipes(line);
        if (pipes.Count == 0) return 0;
        var p = pipes[Math.Clamp(cell, 0, pipes.Count - 1)] + 1;
        return p < line.Length && line[p] == ' ' ? p + 1 : p;
    }

    private static TableEdit Replace(Lines lines, int first, int last, List<string> newLines, int caretLine, int caretColumn)
    {
        var start = lines.Start(first);
        var end = lines.End(last);
        var text = string.Join(lines.Newline, newLines);
        var caret = start + newLines.Take(caretLine).Sum(l => l.Length + lines.Newline.Length)
            + Math.Min(caretColumn, newLines[caretLine].Length);
        return new TableEdit(start, end - start, text, caret);
    }

    /// <summary>The text's lines, without their line ends, and where each starts.</summary>
    private sealed class Lines
    {
        private readonly string _text;
        private readonly List<int> _starts = [0];

        public Lines(string text)
        {
            _text = text;
            for (var i = 0; i < text.Length; i++)
                if (text[i] == '\n') _starts.Add(i + 1);
            Newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        public string Newline { get; }

        public int Count => _starts.Count;

        public int Start(int line) => _starts[line];

        /// <summary>Where the line's text ends, before its line end.</summary>
        public int End(int line)
        {
            var end = line + 1 < _starts.Count ? _starts[line + 1] - 1 : _text.Length;
            return end > _starts[line] && _text[end - 1] == '\r' && line + 1 < _starts.Count ? end - 1 : end;
        }

        public string this[int line] => _text[Start(line)..End(line)];

        public int IndexOf(int offset)
        {
            var i = _starts.BinarySearch(Math.Clamp(offset, 0, _text.Length));
            return i >= 0 ? i : ~i - 1;
        }
    }
}
