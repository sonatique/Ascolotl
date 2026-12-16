using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Avalonia;
using AdocNet.Layout;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Services;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.VisualTree;

namespace Ascolotl.App.Views;

/// <summary>One text of a block, which opens on the page alone: a paragraph's or a heading's words, a list item's, each
/// paragraph's in a quote or a note. No marker is in it: not the bullet, the <c>==</c> nor the <c>&gt;</c>.</summary>
/// <param name="Layout">The paragraph, heading, item or title; code, a table and the like inside a list or a quote too, which open as source.</param>
/// <param name="Shown">What draws it on the page, when the page was asked for.</param>
/// <param name="In">What it is in, from the block down: none for a block that is one text.</param>
/// <param name="Start">Where it starts in the source.</param>
/// <param name="Prefix">What its further lines start with in Markdown, as an item's indent.</param>
internal sealed partial record PageText(BlockLayout Layout, Control? Shown, IReadOnlyList<BlockLayout> In, int Start, int Length, string Prefix)
{
    public int End => Start + Length;

    /// <summary>Words one types in as on the page.</summary>
    public bool IsProse => Layout is ParagraphLayout or HeadingLayout or TitleLayout or ListItemLayout or DescriptionListLayout;

    public IReadOnlyList<InlineLayout> Inlines => Layout switch
    {
        ParagraphLayout x => x.Inlines,
        HeadingLayout x => x.Inlines,
        ListItemLayout x => x.Inlines,
        _ => [],
    };

    /// <summary>The texts of <paramref name="block"/> in reading order. None for one that opens whole: code, a table,
    /// a description list, and a list or a quote whose texts can't all be told apart.</summary>
    /// <param name="shown">What draws the block on the page; null when only the places are asked for.</param>
    public static IReadOnlyList<PageText> Of(BlockLayout block, Control? shown, string source, bool markdown, int[] lines)
    {
        if (block is not (ParagraphLayout or HeadingLayout or TitleLayout or ListLayout or QuoteLayout or AdmonitionLayout or ExampleLayout or SidebarLayout))
            return [];
        var finder = new Finder(source, markdown, lines);
        return finder.Add(block, shown, []) ? finder.Found : [];
    }

    /// <summary>Puts <paramref name="host"/> where <paramref name="shown"/> is on the page. Gives what took that place, and what
    /// puts the text back; null when it is on no page.</summary>
    public static (Control Shell, Action Undo)? Replace(Control shown, Control host)
    {
        var shell = host;
        Action? unmark = null;
        // AdocNet up to 1.0.56 draws an item's marker as part of its text: it stays beside the editor.
        if (shown is TextBlock { Inlines: { } inlines } && Marker(inlines) is > 0 and var marks)
        {
            var marker = new TextBlock();
            Move(inlines, marker.Inlines!, marks);
            unmark = () => Move(marker.Inlines!, inlines, marks);
            shell = new Grid { ColumnDefinitions = new("Auto,*"), Children = { marker, host } };
            Grid.SetColumn(host, 1);
        }
        shell.Margin = shown.Margin;
        switch (shown.GetVisualParent())
        {
            case Decorator parent:
                parent.Child = shell;
                return (shell, () => { unmark?.Invoke(); parent.Child = shown; });
            case Panel parent:
                Grid.SetRow(shell, Grid.GetRow(shown));
                Grid.SetColumn(shell, Grid.GetColumn(shown));
                Grid.SetRowSpan(shell, Grid.GetRowSpan(shown));
                Grid.SetColumnSpan(shell, Grid.GetColumnSpan(shown));
                parent.Children[parent.Children.IndexOf(shown)] = shell;
                return (shell, () =>
                {
                    unmark?.Invoke();
                    if (parent.Children.IndexOf(shell) is >= 0 and var at) parent.Children[at] = shown;
                });
            default:
                unmark?.Invoke();
                return null;
        }

        static void Move(InlineCollection from, InlineCollection to, int count)
        {
            var moved = from.Take(count).ToList();
            from.RemoveRange(0, count);
            to.InsertRange(0, moved);
        }
    }

    /// <summary>How many inlines at the start draw a marker: "• ", "1. ", a box and the space after it.</summary>
    private static int Marker(InlineCollection inlines)
    {
        bool Drawn(int i) => i < inlines.Count && AvaloniaRenderer.GetSourceRange(inlines[i]).IsNone; // not a word of the text
        var bullet = Drawn(0) && inlines[0] is Run { Text: { } text } && ItemMarker().IsMatch(text) ? 1 : 0;
        return Drawn(bullet) && inlines[bullet] is InlineUIContainer { Child: Viewbox } && Drawn(bullet + 1) && inlines[bullet + 1] is Run { Text: " " } ? bullet + 2 : bullet;
    }

    /// <summary>How many characters of the text block they are.</summary>
    public static int MarkerLength(InlineCollection inlines) => inlines.Take(Marker(inlines)).Sum(i => i is Run { Text: { } text } ? text.Length : 1);

    [GeneratedRegex(@"^(?:•|\d+\.) $")]
    private static partial Regex ItemMarker();

    private sealed partial class Finder(string source, bool markdown, int[] lines)
    {
        private readonly List<int> _starts = BlockSourceEditing.LineStarts(source);
        private int _next; // the line after the last text: an empty item, which the parser gives no place, is looked for from there

        public List<PageText> Found { get; } = [];

        /// <summary>The texts in <paramref name="block"/>. False when the page or the source isn't as its kind has it.</summary>
        public bool Add(BlockLayout block, Control? shown, BlockLayout[] around)
        {
            if (block is ListLayout list)
            {
                if (shown is not null && (shown as Panel)?.Children.Count != list.Items.Count) return false;
                if (around.Length == 0) _next = Math.Max(0, IncludeExpansionMap.AstLineToEditor(lines, block.Source.Start.Line - 1, fallback: 0));
                for (var i = 0; i < list.Items.Count; i++)
                    if (!AddItem(list.Items[i], (shown as Panel)?.Children[i] as Panel, shown is not null, [.. around, list])) return false;
                return true;
            }
            var blocks = block switch
            {
                QuoteLayout x => x.Blocks,
                AdmonitionLayout x => x.Blocks,
                ExampleLayout x => x.Blocks,
                SidebarLayout x => x.Blocks,
                _ => null,
            };
            if (blocks is not null)
            {
                // An example with a title is that, then the frame.
                var frame = block is ExampleLayout && shown is Panel { Children: [_, var below] } ? below : shown;
                var panel = (frame as Border)?.Child as Panel;
                var others = panel is null ? 0 : panel.Children.Count - blocks.Count; // a label, a title or, below a quote, its credit
                if (shown is not null && panel is null || others is < 0 or > 1) return false;
                var first = block is QuoteLayout ? 0 : others;
                for (var i = 0; i < blocks.Count; i++)
                    if (!Add(blocks[i], panel?.Children[first + i], [.. around, block])) return false;
                return true;
            }
            if (Words(block, around) is not var (start, length)) return block is not ParagraphLayout; // a line across the page has no words
            Found.Add(new(block, shown, around, start, length, PrefixAt(start, around)));
            _next = LineOf(start + length) + 1;
            return true;
        }

        private bool AddItem(ListItemLayout item, Panel? row, bool onPage, BlockLayout[] around)
        {
            if (onPage && row?.Children.Count != item.Blocks.Count + 1) return false;
            // AdocNet after 1.0.56 draws the marker in a column of its own.
            var text = row?.Children[0] is Panel { Children: [.., var words] } ? words : row?.Children[0];
            if (onPage && text is null) return false;
            if (item.Inlines.Any(i => !i.Source.IsNone) || NextEmptyItem() is not null)
            {
                if (ItemWords(item) is not var (start, end)) return false;
                Found.Add(new(item, text, around, start, end - start, PrefixAt(start, around)));
                _next = LineOf(end) + 1;
            }
            for (var i = 0; i < item.Blocks.Count; i++)
                if (!Add(item.Blocks[i], row?.Children[i + 1], [.. around, item])) return false;
            return true;
        }

        /// <summary>An item's words: past its marker and box, to the end of the last line of them.</summary>
        private (int Start, int End)? ItemWords(ListItemLayout item)
        {
            var placed = item.Inlines.Select(i => i.Source).Where(s => !s.IsNone).ToList();
            if (placed.Count == 0) return NextEmptyItem() is { } at ? (at, at) : null;
            var line = IncludeExpansionMap.AstLineToEditor(lines, placed[0].Start.Line - 1, fallback: -1);
            if (line < 0 || line >= _starts.Count) return null;
            var words = Line(line);
            var column = placed[0].Start.Column - 1;
            if (column > words.Length) return null;
            var marker = (markdown ? MarkdownMarkers() : AsciiDocMarker()).Match(words);
            if (!marker.Success) return null;
            // "- - a" has an item in an item; "- a", the item's text may start as a marker does.
            var start = marker.Groups["marker"].Captures.Select(c => c.Index + c.Length).LastOrDefault(end => end <= column);
            if (item.Checked is not null) start += Box().Match(words, start).Length;
            if (start == 0 || start > column) return null;
            // The parser counts on without a comment line.
            var left = placed.Max(s => s.End.Line) - placed[0].Start.Line;
            var last = line;
            for (var i = line + 1; left > 0 && i < _starts.Count; i++)
                if (markdown || !Line(i).StartsWith("//", StringComparison.Ordinal)) (last, left) = (i, left - 1);
            return (_starts[line] + start, _starts[last] + Line(last).Length);
        }

        /// <summary>The place after the marker of the next item that has nothing else on its line.</summary>
        private int? NextEmptyItem()
        {
            for (var i = _next; i < _starts.Count; i++)
                if (EmptyItem().Match(Line(i)) is { Success: true } marker) return _starts[i] + marker.Length;
                else if (Line(i).AsSpan().Trim(" \t>").Length > 0) return null;
            return null;
        }

        /// <summary>A block's words, its marker and the like left out.</summary>
        private (int Start, int Length)? Words(BlockLayout block, BlockLayout[] around)
        {
            if (BlockSourceEditing.ResolveEditorSlice(source, block.Source, lines, _starts) is not var (start, length)) return null;
            var marks = block switch
            {
                TitleLayout title => title.Marker,
                HeadingLayout => HeadingMarker().Match(source, start).Length,
                ParagraphLayout when around is [.., AdmonitionLayout] => Label().Match(source, start).Length,
                _ => 0,
            };
            if (block is ParagraphLayout && around.Length > 0)
            {
                if (around is [.., QuoteLayout] && !markdown && source[start] == '>') return null; // its further lines have theirs
                while (marks < length && source[start + marks] is ' ' or '\t') marks++;
            }
            if (marks >= length) marks = 0;
            // A heading underlined with = or -: the line above.
            if (block is HeadingLayout or TitleLayout && marks == 0 && source.AsSpan(start, length).LastIndexOf('\n') is > 0 and var underline)
                length = source[start + underline - 1] == '\r' ? underline - 1 : underline;
            return (start + marks, length - marks);
        }

        private string PrefixAt(int start, BlockLayout[] around) =>
            markdown && around.Length > 0 ? PageTextEditing.Blanked(source[_starts[LineOf(start)]..start]) : "";

        private int LineOf(int at) => _starts.BinarySearch(at) is var line && line >= 0 ? line : ~line - 1;

        private string Line(int line) => source[_starts[line]..(line + 1 < _starts.Count ? _starts[line + 1] - 1 : source.Length)].TrimEnd('\r');

        [GeneratedRegex(@"^[ \t]*(?<marker>(?:\*+|\.+|-)[ \t]+)")]
        private static partial Regex AsciiDocMarker();

        [GeneratedRegex(@"^[ \t>]*(?<marker>(?:[-*+]|\d{1,9}[.)])[ \t]+)+")]
        private static partial Regex MarkdownMarkers();

        [GeneratedRegex(@"\G\[[ xX*]\][ \t]+")]
        private static partial Regex Box();

        [GeneratedRegex(@"^[ \t>]*(?:[-*+]|\d{1,9}[.)])[ \t]+(?:\[[ xX]\][ \t]+)?$")]
        private static partial Regex EmptyItem();

        [GeneratedRegex(@"\G(?:=+|#{1,6})[ \t]+")]
        private static partial Regex HeadingMarker();

        [GeneratedRegex(@"\G[A-Z]+:[ \t]+")]
        private static partial Regex Label();
    }
}
