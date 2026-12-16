using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Layout;
using AdocNet.Layout.Builders;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Services;

namespace Ascolotl.App.Views;

/// <summary>What the page makes of a text open on it, found by the parser: the runs it gives a look,
/// with their marks, and the line breaks it shows as spaces.</summary>
/// <param name="Runs">In the text's order, a run before those inside it.</param>
/// <param name="Joined">Where each line that goes on in the next one ends.</param>
/// <param name="Prefixes">What lines start with that the page leaves out: the <c>&gt;</c> of a quote, an item's indent.</param>
internal sealed partial record LiveMarks(IReadOnlyList<LiveMarks.Run> Runs, IReadOnlyList<int> Joined, IReadOnlyList<(int Start, int Length)> Prefixes)
{
    /// <summary>A run from <paramref name="Start"/> to <paramref name="End"/>: its words, between
    /// <paramref name="TextStart"/> and <paramref name="TextEnd"/>, and a mark on each side of them.</summary>
    public readonly record struct Run(int Start, int TextStart, int TextEnd, int End, InlineLayout Look);

    public static readonly LiveMarks None = new([], [], []);

    // Parsed in front of the text: the first lines of a document are read another way (title, author, attributes).
    private const string Lead = "x\n\n";
    private const int LeadLines = 2;

    // A character no mark or word is made of, which keeps the parser from replacing what it stands for, and so the columns.
    private const char Blank = '\uE000';

    private static readonly LayoutBuilder Builder = new();

    /// <param name="attributes">The document's AsciiDoc attributes: some switch syntax on.</param>
    /// <param name="keepLines">Every line break shows on the page (<c>%hardbreaks</c>).</param>
    /// <param name="quotes">For a text in a list or a quote, in how many quotes: its further lines have their marks, or an indent.</param>
    public static LiveMarks Find(string text, bool markdown, IReadOnlyDictionary<string, string>? attributes = null, bool keepLines = false, int? quotes = null)
    {
        IReadOnlyList<(int Start, int Length)> prefixes = quotes is { } depth
            ? [.. PageTextEditing.FurtherPrefix(depth).Matches(text).Where(m => m.Length > 0).Select(m => (m.Index, m.Length))] : [];
        if (markdown && quotes > 0) // a > would start a quote
            foreach (var (at, length) in prefixes) text = text.Remove(at, length).Insert(at, new string(' ', length));
        var parsed = markdown ? text : UnplacedLine().Replace(text, m => new string(Blank, m.Length)).Replace('{', Blank);
        IReadOnlyList<BlockLayout> blocks;
        try
        {
            blocks = Builder.Build(DocumentParser.Parse(Lead + parsed, markdown, basePath: null, attributes).Document).Children;
        }
        catch (Exception)
        {
            return None with { Prefixes = prefixes }; // shown as written, never the app down
        }

        var finder = new Finder(text, markdown);
        foreach (var block in blocks)
        {
            var breaks = finder.Breaks.Count;
            finder.Add(block);
            if (!keepLines && block is ParagraphLayout { Source.IsNone: false } paragraph)
                finder.Join(paragraph.Source, finder.Breaks.Skip(breaks), parsed);
        }
        // A mark is hidden with the line break in it, so only where the lines are one.
        return new([.. finder.Runs.Where(r => Flows(r.Start, r.TextStart) && Flows(r.TextEnd, r.End))], finder.Joined, prefixes);

        bool Flows(int start, int end)
        {
            for (var i = text.IndexOf('\n', start, end - start); i >= 0; i = text.IndexOf('\n', i + 1, end - i - 1))
                if (!finder.Joined.Contains(finder.LineEnd(i))) return false;
            return true;
        }
    }

    /// <summary>A comment or a directive: the parser drops or replaces the line, and counts on without it.</summary>
    [GeneratedRegex(@"^(?://|(?:include|ifn?def|ifeval|endif)::).*?(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex UnplacedLine();

    [GeneratedRegex(@"\G[A-Z]+:[ \t]+")]
    private static partial Regex AdmonitionLabel();

    private sealed class Finder
    {
        private readonly string _text;
        private readonly bool _markdown;
        private readonly List<int> _lines = [0];
        private (int Line, int Columns) _label; // NOTE: and its like, which the places on their line leave out

        public List<Run> Runs { get; } = [];
        public List<int> Joined { get; } = [];
        public List<SourceRange> Breaks { get; } = [];

        public Finder(string text, bool markdown)
        {
            (_text, _markdown) = (text, markdown);
            for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) _lines.Add(i + 1);
        }

        /// <summary>Where the line broken at <paramref name="newline"/> ends.</summary>
        public int LineEnd(int newline) => newline > 0 && _text[newline - 1] == '\r' ? newline - 1 : newline;

        public void Add(BlockLayout block)
        {
            switch (block)
            {
                case ParagraphLayout x: Add(x.Inlines); break;
                case HeadingLayout x: Add(x.Inlines); break;
                case ListLayout x: foreach (var item in x.Items) Add(item); break;
                case ListItemLayout x: Add(x.Inlines); Add(x.Blocks); break;
                case DescriptionListLayout x: foreach (var item in x.Items) { Add(item.Term); Add(item.Description); } break;
                case AdmonitionLayout x:
                    // AdocNet after 1.0.56 places the words past the label itself.
                    var placed = x.Blocks is [ParagraphLayout { Inlines: [var first, ..] }, ..] && first.Source.Start.Column > x.Source.Start.Column;
                    if (!placed && Offset(x.Source.Start) is >= 0 and var at && AdmonitionLabel().Match(_text, at) is { Success: true } label)
                        _label = (x.Source.Start.Line, label.Length);
                    Add(x.Blocks);
                    break;
                case QuoteLayout x: Add(x.Blocks); break;
                case ExampleLayout x: Add(x.Blocks); break;
                case SidebarLayout x: Add(x.Blocks); break;
            }
        }

        private void Add(IEnumerable<BlockLayout> blocks)
        {
            foreach (var block in blocks) Add(block);
        }

        private void Add(IEnumerable<InlineLayout> inlines) => Add(inlines, 0, _text.Length);

        /// <summary>The runs among <paramref name="inlines"/> that lie one after the other from <paramref name="from"/> to
        /// <paramref name="to"/>. One that doesn't, or lacks the marks of its kind, is left out: it shows as written.</summary>
        private void Add(IEnumerable<InlineLayout> inlines, int from, int to)
        {
            foreach (var inline in inlines)
            {
                if (inline is LineBreakRun) Breaks.Add(inline.Source);
                var (start, end) = inline.Source.IsNone ? (-1, -1) : (Offset(inline.Source.Start), Offset(inline.Source.End) + 1);
                if (start >= from && end <= to && start < end && Marks(inline, _text.AsSpan(start, end - start)) is var (open, close))
                {
                    Runs.Add(new Run(start, start + open, end - close, end, inline));
                    Add(Children(inline), start + open, end - close);
                    from = end;
                }
                else
                    Add(Children(inline), from, to);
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
            var offset = _lines[line] + at.Column - 1 + (at.Line == _label.Line ? _label.Columns : 0);
            return offset < _text.Length ? offset : -1;
        }

        /// <summary>The lengths of the marks around <paramref name="run"/>, written as <paramref name="s"/>; null when they aren't there.</summary>
        private (int Open, int Close)? Marks(InlineLayout run, ReadOnlySpan<char> s)
        {
            if (run is LinkRun or TextRun) return Label(run, s);
            // AsciiDoc: the roles or the anchor, [.red]#so#.
            var list = !_markdown && s[0] == '[' ? s.IndexOf(']') + 1 : 0;
            var kinds = run switch
            {
                BoldRun => _markdown ? "*_" : "*#",
                ItalicRun => _markdown ? "*_" : "_",
                MonoRun => "`",
                HighlightRun => _markdown ? "=" : "#",
                StrikethroughRun => _markdown ? "~" : "#",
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
                    : s[0] == '[' && s.IndexOf("](") is > 0 and var to && Plain(s[1..to]) == Plain(label) ? (1, s.Length - to) : null;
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

        private static IReadOnlyList<InlineLayout> Children(InlineLayout run) => run switch
        {
            BoldRun x => x.Children,
            ItalicRun x => x.Children,
            MonoRun x => x.Children,
            HighlightRun x => x.Children,
            StrikethroughRun x => x.Children,
            SuperscriptRun x => x.Children,
            SubscriptRun x => x.Children,
            LinkRun x => x.Children,
            _ => [],
        };
    }
}
