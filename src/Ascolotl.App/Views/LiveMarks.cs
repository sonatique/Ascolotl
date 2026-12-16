using System.Text;
using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Layout;
using AdocNet.Layout.Builders;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Services;

namespace Ascolotl.App.Views;

/// <summary>What the page makes of a text open on it, found by the parser: the runs it gives a look,
/// with their marks, what it shows in place of the source, and the line breaks it shows as spaces.</summary>
/// <param name="Runs">In the text's order, a run before those inside it.</param>
/// <param name="Joined">Where each line that goes on in the next one ends.</param>
/// <param name="Prefixes">What lines start with that the page leaves out: the <c>&gt;</c> of a quote, an item's indent.</param>
/// <param name="Swaps">In the text's order, none over another.</param>
/// <param name="Breaks">The line breaks that show on the page, with what marks them.</param>
/// <param name="Links">The links and the footnotes as written, in the text's order: the page may know more of them.</param>
internal sealed partial record LiveMarks(IReadOnlyList<LiveMarks.Run> Runs, IReadOnlyList<int> Joined, IReadOnlyList<(int Start, int Length)> Prefixes,
    IReadOnlyList<LiveMarks.Swap> Swaps, IReadOnlyList<(int Start, int End)> Breaks, IReadOnlyList<string> Links)
{
    /// <summary>A run from <paramref name="Start"/> to <paramref name="End"/>: its words, between
    /// <paramref name="TextStart"/> and <paramref name="TextEnd"/>, and a mark on each side of them.</summary>
    public readonly record struct Run(int Start, int TextStart, int TextEnd, int End, InlineLayout Look);

    /// <summary>What the page shows for the source from <paramref name="Start"/> to <paramref name="End"/>, which isn't what is
    /// written there: an attribute's value, a dash, a footnote's number, a picture. No piece where it shows nothing.</summary>
    public readonly record struct Swap(int Start, int End, IReadOnlyList<Piece> Pieces);

    /// <param name="Looks">What gives the words their look, from the outside in.</param>
    /// <param name="Object">A picture or a formula, drawn in place of words.</param>
    public sealed record Piece(string Text, IReadOnlyList<InlineLayout> Looks, InlineLayout? Object = null);

    public static readonly LiveMarks None = new([], [], [], [], [], []);

    // Parsed in front of the text: the first lines of a document are read another way (title, author, attributes).
    private const string Lead = "x\n\n";
    private const int LeadLines = 2;

    // A character no mark or word is made of, which keeps the parser from replacing what it stands for, and so the columns.
    private const char Blank = '\uE000';

    private static readonly LayoutBuilder Builder = new();

    /// <param name="attributes">The document's AsciiDoc attributes: some switch syntax on.</param>
    /// <param name="keepLines">Every line break shows on the page (<c>%hardbreaks</c>).</param>
    /// <param name="quotes">For a text in a list or a quote, in how many quotes: its further lines have their marks, or an indent.</param>
    /// <param name="definitions">In Markdown, the document's lines for its <c>[ref]</c> links and <c>[^1]</c> footnotes.</param>
    /// <param name="page">What the page makes of the <see cref="Links"/>. A footnote's number and the title <c>&lt;&lt;id&gt;&gt;</c>
    /// shows aren't in the text: without them it shows as written.</param>
    public static LiveMarks Find(string text, bool markdown, IReadOnlyDictionary<string, string>? attributes = null, bool keepLines = false, int? quotes = null,
        string definitions = "", IReadOnlyDictionary<string, InlineLayout>? page = null)
    {
        IReadOnlyList<(int Start, int Length)> prefixes = quotes is { } depth
            ? [.. PageTextEditing.FurtherPrefix(depth).Matches(text).Where(m => m.Length > 0).Select(m => (m.Index, m.Length))] : [];
        if (markdown && quotes > 0) // a > would start a quote
            foreach (var (at, length) in prefixes) text = text.Remove(at, length).Insert(at, new string(' ', length));
        var source = markdown ? new Expanded(text) : new Expanded(UnplacedLine().Replace(text, m => new string(Blank, m.Length)), attributes);
        var parsed = source.Text;
        IReadOnlyList<BlockLayout> blocks;
        try
        {
            blocks = Builder.Build(DocumentParser.Parse(Lead + parsed + "\n\n" + definitions, markdown, basePath: null, attributes).Document).Children;
        }
        catch (Exception)
        {
            return None with { Prefixes = prefixes }; // shown as written, never the app down
        }

        var finder = new Finder(parsed, markdown, page);
        foreach (var block in blocks)
        {
            var breaks = finder.Breaks.Count;
            finder.Add(block, whole: true);
            if (!keepLines && block is ParagraphLayout { Source.IsNone: false } paragraph)
                finder.Join(paragraph.Source, finder.Breaks.Skip(breaks), parsed);
        }
        var swaps = source.BringBack(finder.Runs, finder.Swaps);
        var runs = finder.Runs.Select(r => new Run(source.At(r.Start), source.At(r.TextStart), source.At(r.TextEnd, end: true), source.At(r.End, end: true), r.Look));
        int[] joined = [.. finder.Joined.Select(at => source.At(at))];
        // A mark is hidden with the line break in it, so only where the lines are one.
        return new([.. runs.Where(r => Flows(r.Start, r.TextStart) && Flows(r.TextEnd, r.End))], joined, prefixes, [.. swaps.Where(s => Flows(s.Start, s.End))],
            [.. finder.Kept.Select(b => (source.At(b.Start), source.At(b.End, end: true)))], finder.Links);

        bool Flows(int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                if (text[i] is not ('\r' or '\n')) continue;
                if (!joined.Contains(i)) return false;
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' && ++i == end) return false; // half a line break
            }
            return true;
        }
    }

    /// <summary>For a table's cell: the page shows its <c>\|</c> as a bar.</summary>
    public LiveMarks WithBars(string text, bool markdown)
    {
        var swaps = Swaps.ToList();
        for (var at = text.IndexOf("\\|", StringComparison.Ordinal); at >= 0; at = text.IndexOf("\\|", at + 2, StringComparison.Ordinal))
        {
            // Markdown's own \ is found already, and in code the page shows it.
            if (swaps.RemoveAll(s => s.Start >= at && s.End <= at + 2) == 0 && markdown || swaps.Any(s => s.Start < at + 2 && s.End > at)) continue;
            swaps.Add(new(at, at + 2, [new("|", [])]));
        }
        return this with { Swaps = [.. swaps.OrderBy(s => s.Start)] };
    }

    /// <summary>What the page shows for <paramref name="text"/> from <paramref name="at"/> on, piece after piece: where each is
    /// in the source, and its words; none for a mark.</summary>
    /// <param name="drawn">The words a swap is drawn as.</param>
    public IEnumerable<(int Start, int End, string Words)> Walk(string text, int at, Func<Swap, string> drawn)
    {
        var prefixes = Prefixes.ToDictionary(p => p.Start, p => p.Length);
        while (at < text.Length)
        {
            var (end, words) = Next(at);
            yield return (at, end, words);
            at = end;
        }

        (int End, string Words) Next(int from)
        {
            if (Breaks.FirstOrDefault(b => b.Start == from) is { End: > 0 } kept) return (kept.End + prefixes.GetValueOrDefault(kept.End), Environment.NewLine);
            foreach (var run in Runs)
                if (run.Start == from && run.TextStart > from) return (run.TextStart, "");
                else if (run.TextEnd == from && run.End > from) return (run.End, "");
            if (Swaps.FirstOrDefault(s => s.Start == from) is { End: > 0 } swap) return (swap.End, drawn(swap));
            var end = from + (from + 1 < text.Length && text[from] == '\r' && text[from + 1] == '\n' ? 2 : 1);
            return (end + prefixes.GetValueOrDefault(end), text[from] is '\r' or '\n' ? " " : text[from].ToString());
        }
    }

    /// <summary>Where the words from <paramref name="start"/> to <paramref name="end"/> in <paramref name="shown"/>, what the page has for
    /// all of <paramref name="text"/>, are written in it. Null where they can't be changed for themselves: they are part of a value or a
    /// footnote's number, or one of the marks around other words is among them.</summary>
    /// <param name="remove">They go: with the marks that are left around nothing.</param>
    public (int Start, int End)? Written(string text, string shown, int start, int end, bool remove)
    {
        var (from, to) = (-1, -1);
        var page = new StringBuilder();
        foreach (var (at, next, words) in Walk(text, 0, s => string.Concat(s.Pieces.Select(p => p.Object is null ? p.Text : " "))))
        {
            if (words.Length == 0) continue;
            if (page.Length == start) from = at;
            page.Append(words);
            if (page.Length == end) to = next;
        }
        if (from < 0 || to < 0 || page.ToString().TrimEnd() != shown.TrimEnd()
            || Swaps.Any(s => s.Start < to && s.End > from && (s.Pieces is not [{ Object: null }] || text.AsSpan(s.Start, s.End - s.Start).IndexOfAny("[{<") >= 0))
            // The words of a Markdown [link] say where it leads, too.
            || Runs.Any(r => r.Look is LinkRun && text[r.Start] == '[' && r.End == r.TextEnd + 1 && r.TextStart <= from && to <= r.TextEnd))
            return null;
        for (var grown = true; grown;)
        {
            grown = false;
            foreach (var run in Runs)
            {
                var opens = run.TextStart > run.Start && run.Start >= from && run.TextStart <= to;
                var closes = run.End > run.TextEnd && run.TextEnd >= from && run.End <= to;
                if (run.Start >= from && run.End <= to) continue;
                var (first, last) = (run.TextStart == from, run.TextEnd == to);
                if (!opens && !closes && !(remove && first && last)) continue;
                if (!first && !last) return null;
                (from, to, grown) = (first ? run.Start : from, last ? run.End : to, true);
            }
        }
        return (from, to);
    }

    /// <summary>The link at <paramref name="at"/>: where it is written, its words in it, null when they come from elsewhere or
    /// are the address itself, and where it leads. Not a footnote's number.</summary>
    public (int Start, int End, (int Start, int End)? Words, string Href)? LinkAt(int at)
    {
        foreach (var run in Runs)
            if (run.Look is LinkRun link && run.Start <= at && at <= run.End)
                return (run.Start, run.End, run.TextStart > run.Start ? (run.TextStart, run.TextEnd) : null, link.Href);
        foreach (var swap in Swaps)
            if (swap.Start <= at && at <= swap.End && swap.Pieces.SelectMany(p => p.Looks).OfType<LinkRun>().FirstOrDefault() is { } link
                && !swap.Pieces.Any(p => p.Looks.Any(IsFootnote)))
                return (swap.Start, swap.End, null, link.Href);
        return null;
    }

    /// <summary>What the page has for each of the <see cref="Links"/>, where it is <paramref name="inlines"/>; null when they aren't as many.</summary>
    public Dictionary<string, InlineLayout>? Known(IEnumerable<InlineLayout> inlines)
    {
        var known = LinksIn(inlines).ToList();
        if (known.Count != Links.Count) return null;
        var page = new Dictionary<string, InlineLayout>();
        foreach (var (written, link) in Links.Zip(known)) page[written] = link;
        return page;
    }

    /// <summary>The links and footnotes among <paramref name="inlines"/>, as in <see cref="Links"/>.</summary>
    public static IEnumerable<InlineLayout> LinksIn(IEnumerable<InlineLayout> inlines) =>
        inlines.SelectMany(i => IsLink(i) ? [i] : LinksIn(Children(i)));

    private static bool IsLink(InlineLayout inline) => inline is LinkRun || IsFootnote(inline);

    private static bool IsFootnote(InlineLayout inline) =>
        inline is SuperscriptRun { Children: [LinkRun { Href: var to }] } && to.StartsWith("#_footnotedef", StringComparison.Ordinal);

    /// <summary>What <paramref name="inline"/> shows on the page.</summary>
    private static IEnumerable<Piece> Pieces(InlineLayout inline, IReadOnlyList<InlineLayout> looks)
    {
        looks = [.. looks, inline];
        return inline switch
        {
            TextRun { Text: var text } => text.Length == 0 ? [] : [new(text.Replace(Blank, '{'), [.. looks.SkipLast(1)])],
            ImageRun or StemRun => [new("", [.. looks.SkipLast(1)], inline)],
            // As the page draws them: thin spaces for the edges of each key.
            KeyboardRun keys => keys.Keys.SelectMany((key, i) => new Piece[] { new(i == 0 ? "" : "+", []), new($"\u2009{key}\u2009", looks) }).Where(p => p.Text != ""),
            _ => Children(inline).SelectMany(child => Pieces(child, looks)),
        };
    }

    private static IReadOnlyList<InlineLayout> Children(InlineLayout run) => run switch
    {
        BoldRun x => x.Children,
        ItalicRun x => x.Children,
        MonoRun x => x.Children,
        HighlightRun x => x.Children,
        StrikethroughRun x => x.Children,
        UnderlineRun x => x.Children,
        SuperscriptRun x => x.Children,
        SubscriptRun x => x.Children,
        LinkRun x => x.Children,
        _ => [],
    };

    /// <summary>A comment or a directive: the parser drops or replaces the line, and counts on without it.</summary>
    [GeneratedRegex(@"^(?://|(?:include|ifn?def|ifeval|endif)::).*?(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex UnplacedLine();

    /// <summary>A text with its attributes replaced by their values, as the parser has it before it looks for anything else,
    /// and the way back to the text as written.</summary>
    // ponytail: {counter:x} and {x?y} show as written, and an attribute set twice in the document has its last value.
    private sealed partial class Expanded
    {
        private readonly List<(int Start, int End, int From, int To)> _values = []; // in Text, and what stands for each as written

        public string Text { get; }

        public Expanded(string markdown) => Text = markdown;

        public Expanded(string written, IReadOnlyDictionary<string, string>? attributes)
        {
            var text = new StringBuilder();
            var at = 0;
            foreach (Match match in Reference().Matches(written))
            {
                text.Append(written, at, match.Index - at);
                at = match.Index + match.Length;
                var start = text.Length;
                if (match.Value[0] == '\\') text.Append(Blank);
                else if (match.Groups["name"] is { Success: true } name && attributes?.TryGetValue(name.Value, out var value) == true && !value.Contains('\n'))
                    text.Append(value.Replace('{', Blank));
                else
                {
                    text.Append(match.Value.Replace('{', Blank));
                    continue;
                }
                _values.Add((start, text.Length, match.Index, at));
            }
            Text = text.Append(written, at, written.Length - at).ToString();
        }

        /// <summary>Where a place in <see cref="Text"/> is in the text as written. Within a value that is where its name
        /// starts, or <paramref name="end"/>s; beside an empty one, past it, or before it.</summary>
        public int At(int offset, bool end = false)
        {
            var moved = 0;
            foreach (var value in _values)
            {
                if (offset < value.Start || offset == value.Start && (end || value.End > value.Start)) break;
                if (offset < value.End) return end ? value.To : value.From;
                moved = value.To - value.End;
            }
            return offset + moved;
        }

        /// <summary><paramref name="swaps"/> and the values that aren't hidden with a mark, in the text as written. What lies
        /// in a value, or has a mark that ends in one, leaves <paramref name="runs"/>: the value has its look itself.</summary>
        public List<Swap> BringBack(List<Run> runs, List<Swap> swaps)
        {
            var found = new List<Swap>();
            foreach (var value in _values)
            {
                if (runs.Any(r => Holds(At(r.Start), At(r.TextStart)) || Holds(At(r.TextEnd, end: true), At(r.End, end: true))) || found.Any(s => Holds(s.Start, s.End))) continue;
                // With what begins or ends in it, as the dash of a value that ends in a - before another.
                var (start, end) = (value.Start, value.End);
                for (var grown = true; grown;)
                {
                    grown = false;
                    foreach (var (from, to) in swaps.Select(s => (s.Start, s.End)).Concat(_values.Select(v => (v.Start, v.End))))
                        if (from < end && to > start && (from < start || to > end)) (start, end, grown) = (Math.Min(start, from), Math.Max(end, to), true);
                }
                var inside = runs.Where(r => r.Start >= start && r.End <= end).ToList();
                found.Add(new(start == value.Start ? value.From : At(start), end == value.End ? value.To : At(end, end: true), Shown(start, end, inside, swaps)));
                runs.RemoveAll(r => inside.Contains(r) || new[] { r.Start, r.TextStart, r.TextEnd, r.End }.Any(at => at > start && at < end));
                swaps.RemoveAll(s => s.Start >= start && s.End <= end);

                bool Holds(int from, int to) => from <= value.From && value.To <= to;
            }
            var sorted = new List<Swap>();
            foreach (var swap in found.Concat(swaps.Select(s => s with { Start = At(s.Start), End = At(s.End, end: true) })).OrderBy(s => s.Start))
                if (swap.End > swap.Start && (sorted.Count == 0 || sorted[^1].End <= swap.Start)) sorted.Add(swap);
            return sorted;
        }

        /// <summary>What the page shows of <see cref="Text"/> from <paramref name="start"/> to <paramref name="end"/>.</summary>
        private List<Piece> Shown(int start, int end, List<Run> runs, List<Swap> swaps)
        {
            var pieces = new List<Piece>();
            for (var at = start; at < end;)
            {
                var looks = runs.Where(r => r.TextStart <= at && at < r.TextEnd).Select(r => r.Look).ToList();
                if (swaps.Find(s => s.Start == at) is { Pieces: { } swapped, End: var next })
                {
                    pieces.AddRange(swapped.Select(p => p with { Looks = [.. looks, .. p.Looks] }));
                    at = next;
                }
                else if (runs.Find(r => r.Start <= at && at < r.TextStart) is { Look: not null } opening) at = opening.TextStart;
                else if (runs.Find(r => r.TextEnd <= at && at < r.End) is { Look: not null } closing) at = closing.End;
                else
                {
                    var shown = Text[at++] is var c && c == Blank ? "{" : c.ToString();
                    if (pieces is [.., { Object: null } last] && last.Looks.SequenceEqual(looks)) pieces[^1] = last with { Text = last.Text + shown };
                    else pieces.Add(new(shown, looks));
                }
            }
            return pieces;
        }

        [GeneratedRegex(@"\\\{|\{(?:(?<name>[\p{L}_][\p{L}\p{Nd}_-]*)\})?")]
        private static partial Regex Reference();
    }

    private sealed class Finder
    {
        private readonly string _text;
        private readonly bool _markdown;
        private readonly IReadOnlyDictionary<string, InlineLayout>? _page;
        private readonly List<int> _lines = [0];

        public List<Run> Runs { get; } = [];
        public List<int> Joined { get; } = [];
        public List<SourceRange> Breaks { get; } = [];
        public List<(int Start, int End)> Kept { get; } = [];
        public List<Swap> Swaps { get; } = [];
        public List<string> Links { get; } = [];

        public Finder(string text, bool markdown, IReadOnlyDictionary<string, InlineLayout>? page)
        {
            (_text, _markdown, _page) = (text, markdown, page);
            for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) _lines.Add(i + 1);
        }

        /// <summary>Where the line broken at <paramref name="newline"/> ends.</summary>
        public int LineEnd(int newline) => newline > 0 && _text[newline - 1] == '\r' ? newline - 1 : newline;

        /// <param name="whole">What the page doesn't show of the source of a paragraph is hidden too, not only between its words.</param>
        public void Add(BlockLayout block, bool whole = false)
        {
            switch (block)
            {
                case ParagraphLayout x when whole && !x.Source.IsNone && Offset(x.Source.Start) is >= 0 and var start:
                    Add(x.Inlines, start, Offset(x.Source.End) is >= 0 and var last ? last + 1 : _text.Length, whole: true);
                    break;
                case ParagraphLayout x: Add(x.Inlines); break;
                case HeadingLayout x: Add(x.Inlines); break;
                case ListLayout x: foreach (var item in x.Items) Add(item); break;
                case ListItemLayout x: Add(x.Inlines); Add(x.Blocks); break;
                case DescriptionListLayout x: foreach (var item in x.Items) { Add(item.Term); Add(item.Description); } break;
                case AdmonitionLayout x: Add(x.Blocks); break;
                case QuoteLayout x: Add(x.Blocks); break;
                case ExampleLayout x: Add(x.Blocks); break;
                case SidebarLayout x: Add(x.Blocks); break;
            }
        }

        private void Add(IEnumerable<BlockLayout> blocks)
        {
            foreach (var block in blocks) Add(block);
        }

        private void Add(IReadOnlyList<InlineLayout> inlines) => Add(inlines, 0, _text.Length, whole: false);

        /// <summary>The runs among <paramref name="inlines"/> that lie one after the other from <paramref name="from"/> to
        /// <paramref name="to"/>, and what shows something else than is written. One that doesn't lie there shows as written.</summary>
        private void Add(IReadOnlyList<InlineLayout> inlines, int from, int to, bool whole)
        {
            if (whole && inlines.Count > 0 && inlines.All(i => i is TextRun && i.Source.IsNone)) // a link's words have no place of their own
            {
                Align(from, to, string.Concat(inlines.Cast<TextRun>().Select(t => t.Text)));
                return;
            }
            var placed = inlines.All(i => !i.Source.IsNone);
            var begun = whole && placed;
            foreach (var inline in inlines)
            {
                var (start, end) = inline.Source.IsNone ? (-1, -1) : (Offset(inline.Source.Start), Offset(inline.Source.End) + 1);
                if (inline is LineBreakRun)
                {
                    Breaks.Add(inline.Source);
                    if (start < from || _text.IndexOf('\n', start) is not (>= 0 and var line) || line >= to) continue;
                    if (begun && string.IsNullOrWhiteSpace(_text[from..start])) start = from;
                    Kept.Add((start, line + 1));
                    Hide(start, LineEnd(line));
                    from = line + 1;
                    continue;
                }
                if (start < from || end > to || start >= end)
                {
                    Add(Children(inline), from, to, whole: false);
                    placed = begun = false;
                    continue;
                }
                var written = _text[start..end];
                if (IsLink(inline)) Links.Add(written);
                var marks = Marks(inline, written);
                if (inline is TextRun words && marks is null)
                {
                    // Before the words: an anchor, or the mark of a curly quote they start with.
                    var quoted = begun && words.Text is ['“' or '‘', ..] && words.Text[0] != written[0];
                    if (begun && !quoted) Hide(from, start);
                    Align(quoted ? from : start, end, words.Text);
                }
                else
                {
                    if (begun) Hide(from, start);
                    // What it shows, the text alone can't tell for a footnote or a link without words of its own.
                    var known = marks is null && (IsFootnote(inline) || written.StartsWith("<<") || written.StartsWith("xref:"))
                        ? _page?.GetValueOrDefault(written) : inline;
                    if (marks is var (open, close))
                    {
                        Runs.Add(new Run(start, start + open, end - close, end, inline));
                        Add(Children(inline), start + open, end - close, whole: true);
                    }
                    else if (known is not null) Swaps.Add(new(start, end, [.. Pieces(known, [])]));
                }
                from = end;
                begun = placed;
            }
            if (whole && begun && inlines.Count > 0) Hide(from, to);
        }

        /// <summary>A stretch the page shows nothing of: an anchor, an index term. Spaces stay, but for the indent of a line.</summary>
        private void Hide(int start, int end)
        {
            if (start < end && (!_text.AsSpan(start, end - start).IsWhiteSpace() || start > 0 && _text[start - 1] == '\n')) Swaps.Add(new(start, end, []));
        }

        /// <summary>Where <paramref name="shown"/> isn't what is written from <paramref name="at"/> to <paramref name="end"/>, the page's goes in its place.</summary>
        private void Align(int at, int end, string shown)
        {
            var of = 0;
            while (at < end || of < shown.Length)
            {
                if (at < end && of < shown.Length && Same(at, of) is > 0 and var same)
                {
                    (at, of) = (at + same, of + 1);
                    continue;
                }
                if (at == end) return; // words that are nowhere in the source
                var (written, given) = Differ();
                if (given == 0) Hide(at, at + written);
                else Swaps.Add(new(at, at + written, [new(shown.Substring(of, given).Replace(Blank, '{'), [])]));
                (at, of) = (at + written, of + given);
            }

            // How long the character at both places is in the source; 0 when they differ. The page has a space for a line break.
            int Same(int i, int k) => i >= end || k >= shown.Length ? 0
                : _text[i] == shown[k] ? 1
                : shown[k] is not (' ' or '\n') ? 0
                : _text[i] == '\n' ? 1
                : _text[i] == '\r' && i + 1 < end && _text[i + 1] == '\n' ? 2 : 0;

            // How far the two go on until they are the same again: two characters near by, one further on.
            (int Written, int Given) Differ()
            {
                foreach (var (most, alike) in new[] { (8, 2), (400, 1) })
                    for (var sum = 1; sum <= most; sum++)
                        for (var given = 0; given < sum && of + given <= shown.Length; given++)
                            if (at + sum - given <= end && Again(at + sum - given, of + given, alike)) return (sum - given, given);
                return (end - at, shown.Length - of);
            }

            bool Again(int i, int k, int alike)
            {
                for (; alike > 0 && (i < end || k < shown.Length); alike--, k++)
                    if (Same(i, k) is > 0 and var same) i += same;
                    else return false;
                return true;
            }
        }

        /// <summary>The line breaks within a paragraph, but those the page keeps and those beside a comment or a directive.</summary>
        public void Join(SourceRange paragraph, IEnumerable<SourceRange> breaks, string parsed)
        {
            var kept = breaks.Select(b => b.Start.Line - LeadLines).ToHashSet();
            var last = Math.Min(paragraph.End.Line - LeadLines, _lines.Count);
            for (var line = Math.Max(1, paragraph.Start.Line - LeadLines); line < last; line++)
            {
                var end = LineEnd(_lines[line] - 1);
                if (!kept.Contains(line) && end > _lines[line - 1] && _lines[line] < _text.Length
                    && parsed[_lines[line - 1]] != Blank && parsed[_lines[line]] != Blank)
                    Joined.Add(end);
            }
        }

        private int Offset(SourcePosition at)
        {
            var line = at.Line - 1 - LeadLines;
            if (line < 0 || line >= _lines.Count) return -1;
            var offset = _lines[line] + at.Column - 1;
            return offset < _text.Length ? offset : -1;
        }

        /// <summary>The lengths of the marks around <paramref name="run"/>, written as <paramref name="s"/>; null when they aren't there.</summary>
        private (int Open, int Close)? Marks(InlineLayout run, ReadOnlySpan<char> s)
        {
            if (run is LinkRun or TextRun) return Label(run, s);
            // <u>so</u>; the rest of the looks' tags are raw.
            if (_markdown && s[0] == '<')
                return s.IndexOf('>') + 1 is > 0 and var tag && s.LastIndexOf('<') is var end && end > tag ? (tag, s.Length - end) : null;
            // AsciiDoc: the roles or the anchor, [.red]#so#.
            var list = !_markdown && s[0] == '[' ? s.IndexOf(']') + 1 : 0;
            var kinds = run switch
            {
                BoldRun => _markdown ? "*_" : "*#",
                ItalicRun => _markdown ? "*_" : "_",
                MonoRun => "`",
                HighlightRun => _markdown ? "=" : "#",
                StrikethroughRun => _markdown ? "~" : "#",
                UnderlineRun => "#",
                SuperscriptRun => "^",
                SubscriptRun => "~",
                _ => "",
            };
            if (list == s.Length || !kinds.Contains(s[list]) || s[^1] != s[list]) return null;
            var mark = s[list];
            s = s[list..];
            var (open, close) = (s.IndexOfAnyExcept(mark), s.Length - 1 - s.LastIndexOfAnyExcept(mark));
            if (open < 0) return null;
            var length = run switch
            {
                MonoRun when _markdown => open,
                BoldRun when _markdown => 2,
                ItalicRun when _markdown => 1,
                SuperscriptRun or SubscriptRun => 1,
                _ => Math.Min(2, Math.Min(open, close)),
            };
            if (open < length || close < length || s.Length <= 2 * length) return null;
            var words = s[length..^length];
            // Code: the spaces that keep its own ` off the marks, and the + that keeps its words as written.
            if (run is MonoRun && words.Length > 2
                && (_markdown ? words[0] == ' ' && words[^1] == ' ' && !words.IsWhiteSpace() : words[0] == '+' && words[^1] == '+'))
                length++;
            return (list + length, length);
        }

        /// <summary>The marks of a link or a macro, around the words it shows.</summary>
        private (int Open, int Close)? Label(InlineLayout run, ReadOnlySpan<char> s)
        {
            var label = run is TextRun text ? text.Text : string.Concat(Children(run).OfType<TextRun>().Select(t => t.Text));
            if (label.Length == 0) return null;
            if (run is LinkRun && s.SequenceEqual(label)) return (0, 0);
            if (_markdown)
                return run is not LinkRun ? null
                    : s.SequenceEqual($"<{label}>") ? (1, 1)
                    // The label comes without the marks within it.
                    // [label](url), [label][ref], [label]
                    : s[0] == '[' && (s.IndexOf("](") is >= 0 and var url ? url : s.IndexOf("][") is >= 0 and var name ? name : s.Length - 1) is var to
                        && Plain(s[1..to]) == Plain(label) ? (1, s.Length - to) : null;
            if (run is LinkRun && s.SequenceEqual($"<{label}>")) return (1, 1);
            if (run is LinkRun && s.StartsWith("<<") && s.EndsWith($"{label}>>") && s[2..^(label.Length + 2)].TrimEnd().EndsWith(","))
                return (s.Length - label.Length - 2, 2);
            if (run is LinkRun && s.EndsWith($"{label}[]")) return (s.Length - label.Length - 2, 2);
            // link:url[label], url[label^], xref:id[label], pass:[label]
            var at = s.IndexOf($"[{label}");
            if (at <= 0 || s[^1] != ']' || s[..at].IndexOfAny(' ', '\n') >= 0 || !s[..at].Contains(':')) return null;
            var after = s[(at + 1 + label.Length)..];
            return after[0] is ']' && after.Length == 1 || after[0] is '^' or ',' && run is LinkRun ? (at + 1, after.Length) : null;
        }

        private static string Plain(ReadOnlySpan<char> label) => string.Concat(label.ToString().Split('*', '_', '`', '~')).Replace('\n', ' ');
    }
}
