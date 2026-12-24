using System.Text.RegularExpressions;
using Ascolotl.Core.Editing.Assist;

namespace Ascolotl.Core.Editing;

/// <summary>What Enter, Backspace and the like make of one text of the page: a list item's, a heading's, a paragraph's in
/// a quote or a note. The text is the stretch from start to end, its marker and the marks of a quote before it. Each
/// gives the new source and where the text to go on in starts.</summary>
public static partial class PageTextEditing
{
    /// <summary>The words after the caret in an item of their own, with what is nested in the item; none after it, or none
    /// before it: a new item there, holding <paramref name="placeholder"/>. Null when no item's marker precedes the text.</summary>
    public static (string Text, int At)? SplitItem(string text, int start, int caret, int end, bool markdown, string placeholder)
    {
        var line = LineStart(text, start);
        if (Lead().Match(text[line..start]) is not { Success: true } lead) return null;
        var own = Blanked(lead.Groups["before"].Value) + lead.Groups["marker"].Value + " ";
        var box = lead.Groups["box"].Success ? "[ ] " : "";
        var next = (markdown ? MarkdownAssist.ContinueList(own + box + "x") : SmartTyping.ContinueList(own + box + "x"))?.Marker;
        if (next is null) return null;
        var before = text[start..caret].TrimEnd();
        var after = text[caret..end].TrimStart();
        var nl = BlockInsertion.NewLine(text);
        if (before.Length == 0 && after.Length > 0)
            return (text.Insert(line, own + box + placeholder + nl), line + own.Length + box.Length);
        var top = text[..start] + before + nl + next;
        return (top + (after.Length == 0 ? placeholder : after) + text[end..], top.Length);
    }

    /// <summary>The item as a paragraph holding <paramref name="words"/>, the list around it ending above and starting again below.</summary>
    public static (string Text, int At) ItemToParagraph(string text, int start, int end, bool markdown, string words)
    {
        var line = LineStart(text, start);
        var quote = markdown ? QuoteMarks().Match(text[line..start]).Value : "";
        var nl = BlockInsertion.NewLine(text);
        var top = text[..line];
        if (!IsBlank(LineAt(text, line - 1))) top += quote.TrimEnd() + nl;
        top += quote;
        var rest = text[end..];
        if (text.IndexOf('\n', end) is >= 0 and var below && !IsBlank(LineAt(text, below + 1))) rest = nl + quote.TrimEnd() + rest;
        return (top + words + rest, top.Length);
    }

    /// <summary>A paragraph of a quote, a note or an item as two of it; <paramref name="placeholder"/> stands in for the one with no words.</summary>
    /// <param name="prefix">What its further lines start with in Markdown.</param>
    /// <param name="attached">It belongs to an AsciiDoc item, held by a <c>+</c> line.</param>
    public static (string Text, int At) SplitParagraph(string text, int start, int caret, int end, string prefix, bool attached, string placeholder)
    {
        var nl = BlockInsertion.NewLine(text);
        var between = nl + (attached ? "+" : prefix.TrimEnd()) + nl + prefix;
        var before = text[start..caret].TrimEnd();
        var after = text[caret..end].TrimStart();
        if (before.Length == 0 && after.Length > 0) return (text.Insert(start, placeholder + between), start);
        var top = text[..start] + before + between;
        return (top + (after.Length == 0 ? placeholder : after) + text[end..], top.Length);
    }

    /// <summary>The heading as a paragraph: its marker goes, or in Markdown the line that underlines it.</summary>
    public static (string Text, int At) HeadingToParagraph(string text, int start, int end)
    {
        var line = LineStart(text, start);
        var marker = HeadingMarker().Match(text[line..start]);
        var rest = text[end..];
        if (marker.Success) rest = ClosingMarks().Replace(rest, "", 1);
        else rest = Underline().Replace(rest, "", 1);
        var at = start - marker.Length;
        return (text[..at] + text[start..end] + rest, at);
    }

    /// <summary>A heading, a list or a block made of a text whose marker, or the marks its lines start with, lie outside it.
    /// The other formats change its words alone.</summary>
    /// <param name="selection">What is selected of the text, or where the caret is.</param>
    /// <param name="heading">For a heading its level; 0 for another text.</param>
    /// <param name="item">It is a list item's.</param>
    /// <param name="level">The heading to make of it; 0 for none.</param>
    /// <returns>The new source and where the caret goes.</returns>
    public static (string Text, int At) Format(string text, int start, int end, (int Start, int Length) selection,
        int heading, bool item, bool markdown, FormatCommand? command, int level, (int Rows, int Columns)? size = null)
    {
        var caret = selection.Start - start;
        var words = text[start..end];
        if (command is FormatCommand.Heading1 or FormatCommand.Heading2 or FormatCommand.Heading3)
            (level, command) = (command.Value - FormatCommand.Heading1 + 1, null);
        var at = start;
        if (heading > 0) (text, at) = HeadingToParagraph(text, start, end);
        // What an AsciiDoc item can't hold in its text; without words it can't hold a block either.
        else if (item && (command is null || !markdown && (command == FormatCommand.Note || selection.Length > 0 || string.IsNullOrWhiteSpace(words))))
        {
            (text, at) = ItemToParagraph(text, start, end, markdown, words);
            item = false;
        }
        if (command is null && (level == 0 || level == heading)) return (text, at + caret);

        var prefix = markdown ? Blanked(text[LineStart(text, at)..at]) : "";
        var rest = text[(at + words.Length)..];
        if (prefix.Length > 0) // the lines without it, for the format to start them with its own
            foreach (var mark in FurtherPrefix(prefix.Count(c => c == '>')).Matches(words).Reverse())
            {
                words = words.Remove(mark.Index, mark.Length);
                if (caret > mark.Index) caret = Math.Max(mark.Index, caret - mark.Length);
            }
        caret = words[..caret].ReplaceLineEndings("\n").Length;
        words = words.ReplaceLineEndings("\n");
        var change = command is { } asked ? TextFormatting.Apply(asked, markdown, words, caret, Math.Min(selection.Length, words.Length - caret), size)
            : TextFormatting.Heading(markdown, words, caret, 0, level);
        var made = words.Remove(change.Start, change.Length).Insert(change.Start, change.Replacement.Text);
        var tail = words[caret..];
        var to = selection.Length == 0 && command is null or FormatCommand.BulletedList or FormatCommand.NumberedList && made.EndsWith(tail, StringComparison.Ordinal)
            ? made.Length - tail.Length
            : change.Start + (change.Replacement.Stops is [var first, ..] ? first.Start : change.Replacement.Text.Length);
        if (item && !markdown) // what follows an item's text belongs to it after a + line
            made = BlankLine().Replace(made, "\n+\n", 1);
        if (item && !markdown && to > words.Length) to++;
        var line = BlockInsertion.NewLine(text) + prefix;
        to += (line.Length - 1) * made.AsSpan(0, to).Count('\n');
        made = made.Replace("\n", line, StringComparison.Ordinal);
        return (text[..at] + made + rest, at + to);
    }

    /// <summary>Bullets in place of the numbers of a list's items, or the other way round.</summary>
    /// <param name="items">Where the text of each starts, and where all that is nested in it ends.</param>
    /// <param name="nested">Where the texts of the items in them start.</param>
    /// <param name="around">Where the texts of the items the list is in start.</param>
    public static IReadOnlyList<ListLevels.Edit> ChangeList(string text, IReadOnlyList<(int Start, int End)> items,
        IReadOnlyList<int> nested, IReadOnlyList<int> around, bool numbered, bool markdown)
    {
        var edits = new List<ListLevels.Edit>();
        (int At, string Text) Marker(int start)
        {
            var line = LineStart(text, start);
            return Lead().Match(text[line..start]).Groups["marker"] is { Success: true } marker ? (line + marker.Index, marker.Value) : (start, "");
        }
        if (!markdown)
        {
            // A level is told by the number of marks: more than the lists of the same kind around it, fewer than those in it.
            var mark = numbered ? '.' : '*';
            List<(int At, string Text)> Same(IEnumerable<int> starts) => [.. starts.Select(Marker).Where(m => m.Text.StartsWith(mark))];
            var outer = Same(around).Select(m => m.Text.Length).DefaultIfEmpty().Max();
            foreach (var (start, _) in items)
                if (Marker(start) is (var at, { Length: > 0 } was)) // "10." is one mark, "**" two
                    edits.Add(new(at, was.Length, new string(mark, Math.Max(was[0] is '*' or '.' ? was.Length : 1, outer + 1))));
            var most = edits.Select(e => e.Text.Length).DefaultIfEmpty().Max();
            var inner = Same(nested);
            if (inner.Count > 0 && most + 1 - inner.Min(m => m.Text.Length) is > 0 and var more)
                edits.AddRange(inner.Select(m => new ListLevels.Edit(m.At, 0, new string(mark, more))));
            return [.. edits.OrderBy(e => e.Start)];
        }
        var number = 0;
        foreach (var (start, end) in items)
        {
            if (Marker(start) is not (var at, { Length: > 0 } was)) continue;
            var now = numbered ? $"{++number}." : "-";
            edits.Add(new(at, was.Length, now));
            // What goes on in the item keeps its indent.
            var before = Blanked(text[LineStart(text, start)..at]);
            for (var next = text.IndexOf('\n', start) + 1; next > 0 && next < end; next = text.IndexOf('\n', next) + 1)
            {
                var indent = next + before.Length;
                if (!text.AsSpan(next).StartsWith(before) || !text.AsSpan(indent).StartsWith(new string(' ', was.Length + 1))) continue;
                var width = now.Length - was.Length;
                if (width != 0) edits.Add(new(indent, Math.Max(0, -width), new string(' ', Math.Max(0, width))));
            }
        }
        return edits;
    }

    /// <summary>The line an item with no words left stands on, with its line break.</summary>
    public static (int Start, int Length) ItemLine(string text, int start)
    {
        var line = LineStart(text, start);
        var next = text.IndexOf('\n', start) is var nl and >= 0 ? nl + 1 : text.Length;
        return (line, next - line);
    }

    /// <summary>Whether only the marks that keep two texts of a quote or an item apart stand between them.</summary>
    public static bool AreNeighbours(string text, int end, int start) =>
        end <= start && text.AsSpan(end, start - end).IndexOfAnyExcept(" \t\r\n>+") < 0;

    /// <summary><paramref name="edits"/> made in <paramref name="text"/>, and where <paramref name="at"/> is then.</summary>
    public static (string Text, int At) Apply(string text, IReadOnlyList<ListLevels.Edit> edits, int at)
    {
        var moved = edits.Where(e => e.Start + e.Length <= at).Sum(e => e.Text.Length - e.Length);
        foreach (var edit in edits.Reverse()) text = text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Text);
        return (text, at + moved);
    }

    /// <summary>What a line starts with that goes on below the one starting with <paramref name="before"/>: the marks of a quote, else spaces.</summary>
    public static string Blanked(string before) => string.Concat(before.Select(c => c is '>' or '\t' ? c : ' '));

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    /// <summary>The line holding <paramref name="at"/>; empty outside the text.</summary>
    private static string LineAt(string text, int at)
    {
        if (at < 0 || at >= text.Length) return "";
        return text[LineStart(text, at)..(text.IndexOf('\n', at) is var nl and >= 0 ? nl : text.Length)];
    }

    private static bool IsBlank(string line) => line.AsSpan().Trim(" \t\r>").IsEmpty;

    // "> 1. [x] ": what comes before the last marker, as in "- - ", holds the item it is in.
    [GeneratedRegex(@"^(?<before>.*?)(?<marker>[-*+]|\*+|\.+|\d{1,9}[.)])[ \t]+(?<box>\[[ xX*]\][ \t]+)?$")]
    private static partial Regex Lead();

    [GeneratedRegex(@"^[ \t]*(?:>[ \t]?)*")]
    private static partial Regex QuoteMarks();

    /// <summary>What each further line of a text starts with: the marks of the quotes it is in, and its indent.</summary>
    public static Regex FurtherPrefix(int quotes) => quotes switch
    {
        0 => FurtherIndent(),
        _ => new Regex(@$"(?<=\n)(?:[ \t]*>){{0,{quotes}}}[ \t]*", RegexOptions.CultureInvariant),
    };

    [GeneratedRegex(@"(?<=\n)[ \t]+")]
    private static partial Regex FurtherIndent();

    [GeneratedRegex(@"\n\n")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"(?:=+|#{1,6})[ \t]+$")]
    private static partial Regex HeadingMarker();

    [GeneratedRegex(@"\A[ \t]+[=#]+[ \t]*(?=\r?(?:\n|\z))")]
    private static partial Regex ClosingMarks();

    [GeneratedRegex(@"\A[ \t]*\r?\n[ \t>]*(?:=+|-+)[ \t]*(?=\r?(?:\n|\z))")]
    private static partial Regex Underline();
}
