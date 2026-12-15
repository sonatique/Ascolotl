using System.Text.RegularExpressions;
using AdocNet.Ast;
using AdocNet.Parser;
using Ascolotl.Core.Services;

namespace Ascolotl.Core.Editing;

/// <summary>Tab and Shift+Tab on list items: one level deeper or back, with everything nested in them. An item goes
/// under the one above it; back, it goes after its parent, and the items that followed it go under it.</summary>
public static partial class ListLevels
{
    public readonly record struct Edit(int Start, int Length, string Text);

    // An item, the one it is nested in, and its place among its siblings.
    private sealed record Item(int Line, ListItemNode Node, ListNode List, Item? Parent);

    /// <summary>The edits for the items that start on the selection's lines: none where they can't move, null when
    /// the first line starts no item, and Tab means something else.</summary>
    public static IReadOnlyList<Edit>? Move(string text, int start, int length, bool back, bool markdown)
    {
        var lines = text.Split('\n');
        var first = text.AsSpan(0, start).Count('\n');
        var last = first + text.AsSpan(start, length).TrimEnd('\n').Count('\n');
        var marker = markdown ? MarkdownMarker() : AsciiDocMarker();
        if (!marker.IsMatch(lines[first])) return null; // cheap, and most often the case

        // An item just begun has no text yet, and the parsers don't all take it for one.
        var filled = lines.Select((l, i) => i >= first && i <= last && marker.Match(l) is { Success: true } m && m.Length == l.TrimEnd('\r').Length ? l.TrimEnd('\r') + "x" : l);
        ParseResult parsed;
        try { parsed = DocumentParser.Parse(string.Join('\n', filled), markdown, null); }
        catch (Exception) { return null; } // the page shows the parser's error; a key must not close the app
        var map = IncludeExpansionMap.FromLineOrigins(parsed.LineOrigins);
        var items = new List<Item>();
        Collect(parsed.Document, null, null);
        if (items.All(i => i.Line != first)) return null; // code that looks like a list

        // The items that move by themselves: the others go with the one they are in, or share its line.
        var moving = items.Where(i => i.Line >= first && i.Line <= last && (i.Parent is null || i.Parent.Line < first)).ToList();
        var changed = (string[])lines.Clone();
        foreach (var siblings in moving.GroupBy(i => i.List))
        {
            var all = items.Where(i => i.List == siblings.Key).ToList();
            var at = all.IndexOf(siblings.First());
            if (back ? siblings.First().Parent is null : at == 0) continue;
            if (markdown) MoveMarkdown([.. siblings], all, at);
            else MoveAsciiDoc([.. siblings], all, at);
        }

        var edits = new List<Edit>();
        for (int i = 0, offset = 0; i < lines.Length; offset += lines[i++].Length + 1)
        {
            var (old, now) = (lines[i], changed[i]);
            if (old == now) continue;
            var tail = 0; // what stays at the line's end: the caret in it stays with it
            while (tail < old.Length && tail < now.Length && old[^(tail + 1)] == now[^(tail + 1)]) tail++;
            edits.Add(new(offset, old.Length - tail, now[..^tail]));
        }
        return edits;

        void Collect(AstNode node, ListNode? list, Item? parent)
        {
            if (node is ListItemNode n && list is not null)
            {
                var line = map.Length == 0 ? n.Source.Start.Line - 1 : IncludeExpansionMap.AstLineToEditor(map, n.Source.Start.Line - 1);
                // An item from an include, or on a line that starts with something else (ifdef::x[* a]), can't be moved here.
                var at = markdown ? n.Source.Start.Column - 1 : 0;
                if (line < 0 || line >= lines.Length || at < 0 || at > lines[line].Length
                    || (markdown ? MarkdownItem() : AsciiDocMarker()).Match(lines[line], at) is not { Success: true, Length: > 0 }) return;
                items.Add(parent = new Item(line, n, list, parent));
            }
            else if (node is not ListNode) parent = null; // a block inside an item holds lists of its own
            foreach (var child in node.Children) Collect(child, node as ListNode, parent);
        }

        IEnumerable<IGrouping<ListNode, Item>> Nested(Item item) => items.Where(i => i.Parent == item).GroupBy(i => i.List);

        // ── AsciiDoc: the marker says the level ──────────────────────────
        string Marker(Item item) => AsciiDocMarker().Match(lines[item.Line]).Groups["marker"].Value;

        void MoveAsciiDoc(List<Item> siblings, List<Item> all, int at)
        {
            var to = back ? Marker(siblings[0].Parent!)
                : Nested(all[at - 1]).LastOrDefault() is { } list ? Marker(list.First())
                : Deeper(Marker(siblings[0]), Marker(all[at - 1]));
            foreach (var item in siblings) Mark(item, to, root: true);
        }

        void Mark(Item item, string to, bool root = false)
        {
            var from = Marker(item);
            changed[item.Line] = to + lines[item.Line][from.Length..];
            foreach (var list in Nested(item))
            {
                var marker = Marker(list.First());
                var same = Numbered(marker) == Numbered(from);
                var next = !same ? marker
                    : root && back ? from // where the items after this one are, now nested in it too
                    : new string(Numbered(marker) ? '.' : '*', Math.Max(1, marker.Length + to.Length - from.Length));
                if (next.Length < to.Length || next.Length == to.Length && Numbered(next) == Numbered(to)) next = Deeper(marker, to);
                foreach (var child in list) Mark(child, next);
            }
        }

        // ── Markdown: the indent does ────────────────────────────────────
        (string Before, string Marker, int Width) Parts(Item item)
        {
            var before = lines[item.Line][..(item.Node.Source.Start.Column - 1)];
            var m = MarkdownItem().Match(lines[item.Line], before.Length);
            return (string.Concat(before.Select(c => c is '>' or '\t' ? c : ' ')), m.Groups["marker"].Value, m.Length);
        }

        void MoveMarkdown(List<Item> siblings, List<Item> all, int at)
        {
            var over = back ? siblings[0].Parent! : all[at - 1];
            var (before, marker, width) = Parts(over);
            var joined = back ? null : Nested(over).LastOrDefault()?.ToList();
            if (joined is not null)
            {
                before = Parts(joined[0]).Before;
                marker = Parts(joined[^1]).Marker;
            }
            else if (!back)
            {
                before += new string(' ', width);
                marker = Parts(siblings[0]).Marker;
                if (char.IsDigit(marker[0])) marker = "0" + marker[^1]; // a list of its own: from 1
            }

            foreach (var item in siblings)
            {
                var (from, old, _) = Parts(item);
                if (char.IsDigit(marker[0])) marker = int.Parse(marker[..^1]) + 1 + marker[^1..];
                var wider = marker.Length - old.Length;
                changed[item.Line] = before + marker + lines[item.Line][(from.Length + old.Length)..];
                for (var i = item.Line + 1; i < End(item); i++)
                    if (lines[i].StartsWith(from, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(lines[i])) // else text that flows on
                        changed[i] = before + Shift(lines[i][from.Length..], wider);
            }
            if (!back) return;

            // The items after them are now in the last one: far enough in for its marker, and from 1.
            var after = all.Skip(at + siblings.Count).ToList();
            if (after.Count == 0) return;
            var (inner, number, _) = Parts(after[0]);
            var room = before.Length + Parts(siblings[^1]).Width + marker.Length - Parts(siblings[^1]).Marker.Length - inner.Length;
            for (var i = after[0].Line; room > 0 && i < End(after[^1]); i++)
                if (lines[i].StartsWith(inner, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(lines[i]))
                    changed[i] = inner + new string(' ', room) + lines[i][inner.Length..];
            if (char.IsDigit(number[0]))
                changed[after[0].Line] = NumberToOne().Replace(changed[after[0].Line], "${before}1", 1);
        }

        int End(Item item) => Math.Min(lines.Length, item.Line + 1 + item.Node.Source.End.Line - item.Node.Source.Start.Line);
    }

    private static string Shift(string line, int by) =>
        by >= 0 ? new string(' ', by) + line : line[Math.Min(-by, line.Length - line.TrimStart(' ').Length)..];

    private static bool Numbered(string marker) => marker[0] == '.';

    private static string Deeper(string marker, string than) => new(Numbered(marker) ? '.' : '*', than.Length + 1);

    [GeneratedRegex(@"^(?<marker>\*+|\.+|-)[ \t]+")]
    private static partial Regex AsciiDocMarker();

    // The line starts an item, perhaps in a quote.
    [GeneratedRegex(@"^[ \t>]*(?:[-*+]|\d{1,9}[.)])[ \t]+")]
    private static partial Regex MarkdownMarker();

    // The marker and the spaces to the item's text; five or more are one, and code.
    [GeneratedRegex(@"\G(?<marker>[-*+]|\d{1,9}[.)])(?: {1,4}(?! )|[ \t]|)")]
    private static partial Regex MarkdownItem();

    [GeneratedRegex(@"^(?<before>[ \t>]*)\d+")]
    private static partial Regex NumberToOne();
}
