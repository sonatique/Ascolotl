using System.Text.RegularExpressions;
using AdocNet.Avalonia;
using AdocNet.Layout;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using LogicalDirection = AvaloniaEdit.Document.LogicalDirection;
using TextRun = Avalonia.Media.TextFormatting.TextRun;

namespace Ascolotl.App.Views;

/// <summary>
/// Shows the text open on the page as the page shows it: the marks of bold, code, links and the like hidden, and
/// values, dashes, footnotes, pictures and formulas in place of what is written, but for those at the caret or the
/// selection, and the source lines of a paragraph flowing as one.
/// The document keeps it all, so offsets, undo and copying are those of the source.
/// </summary>
internal sealed partial class LiveText : VisualLineElementGenerator
{
    private readonly TextEditor _editor;
    private readonly Func<string, IReadOnlyDictionary<string, InlineLayout>, LiveMarks> _find;
    private readonly Func<InlineLayout, (Control? Control, string Words)> _draw;
    private readonly List<CollapsedLineSection> _collapsed = [];
    private LiveMarks _marks = LiveMarks.None;
    private Dictionary<string, InlineLayout> _page = []; // what the page makes of the links and footnotes, by how they are written
    private Dictionary<(int Start, int Nth), (string Written, Control? Control, string Words)> _drawn = []; // the pictures and formulas of the swaps
    private List<(int Start, int Length)> _hidden = []; // in the text's order
    private List<LiveMarks.Swap> _swapped = []; // those not at the caret, the same
    private readonly HashSet<int> _joined = []; // the ends of the lines that go on in the next one
    private readonly Dictionary<int, int> _prefixes = []; // the marks of a quote or an item's indent, by the start of their line
    private bool _pressed;

    /// <param name="find">What the page makes of the text, asked again after every change.</param>
    /// <param name="draw">A picture or a formula as the page draws it, or the words it shows in its place.</param>
    /// <param name="page">The look of the page.</param>
    /// <param name="markColour">For the marks that show.</param>
    public LiveText(TextEditor editor, Func<string, IReadOnlyDictionary<string, InlineLayout>, LiveMarks> find,
        Func<InlineLayout, (Control?, string)> draw, AvaloniaRenderTheme page, IBrush markColour)
    {
        (_editor, _find, _draw) = (editor, find, draw);
        var view = editor.TextArea.TextView;
        view.ElementGenerators.Insert(0, this);
        view.LineTransformers.Add(new Look(this, page, markColour));
        view.LinkTextForegroundBrush = page.LinkBrush;
        editor.Document.Changed += (_, _) => Read();
        editor.TextArea.Caret.PositionChanged += (_, _) => HideMarks();
        editor.TextArea.SelectionChanged += (_, _) => HideMarks();
        // Nothing moves under a pressed button: the click lands where it was aimed, the drag stays steady.
        editor.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _pressed = e.GetCurrentPoint(editor).Properties.IsLeftButtonPressed;
            // The first click of a double-click brought the marks at its word to show, and the text moved under
            // the pointer: the word is the one the caret is in, not what is under the pointer now.
            if (!_pressed || e.ClickCount != 2 || e.KeyModifiers != KeyModifiers.None
                || WordAt(editor.Document.Text, editor.CaretOffset) is not var (start, length)) return;
            editor.Select(start, length);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        editor.AddHandler(InputElement.PointerReleasedEvent, (_, _) => Released(), RoutingStrategies.Bubble, handledEventsToo: true);
        editor.TextArea.PointerCaptureLost += (_, _) => Released();
        Read();

        void Released()
        {
            _pressed = false;
            HideMarks();
        }
    }

    /// <summary>The word at <paramref name="caret"/>, in it or beside it: letters and digits, and a _ between two of them.
    /// Null between spaces or marks.</summary>
    internal static (int Start, int Length)? WordAt(string text, int caret)
    {
        bool InWord(int i) => i >= 0 && i < text.Length && (char.IsLetterOrDigit(text[i])
            || text[i] == '_' && i > 0 && i + 1 < text.Length && char.IsLetterOrDigit(text[i - 1]) && char.IsLetterOrDigit(text[i + 1]));
        var (start, end) = (caret, caret);
        while (InWord(start - 1)) start--;
        while (InWord(end)) end++;
        return end > start ? (start, end - start) : null;
    }

    /// <summary>The place in the text of a character of the page, <paramref name="shown"/> characters into what starts at
    /// <paramref name="start"/>, or into all there is.</summary>
    public (int Offset, int Shown) OffsetOf(int start, int shown)
    {
        var at = Math.Max(0, start); // a click on an item's bullet
        var passed = 0;
        foreach (var (from, end, words) in _marks.Walk(_editor.Document.Text, at, swap => string.Concat(Parts(swap).Select(p => p.Words))))
        {
            if (words.Length == 0) continue;
            if (passed + words.Length > shown) return (from, passed); // the character, or what stands for several
            (at, passed) = (end, passed + words.Length);
        }
        return (passed < shown ? _editor.Document.TextLength : at, passed); // past the last one: before the marks that close it
    }

    /// <summary>The link the caret is in, with nothing selected.</summary>
    public (int Start, int End, (int Start, int End)? Words, string Href)? Link => _editor.SelectionLength > 0 ? null : _marks.LinkAt(_editor.CaretOffset);

    /// <summary>The text is on the page now, which has <paramref name="inlines"/> for it: the numbers of its footnotes, the titles its links lead to.</summary>
    public void Know(IEnumerable<InlineLayout> inlines)
    {
        if (_marks.Known(inlines) is not { } page) return;
        _page = page;
        if (page.Count > 0) Read();
    }

    /// <summary>What a swap is drawn as: words, or a control that counts as one character.</summary>
    private List<(LiveMarks.Piece Piece, Control? Control, string Words)> Parts(LiveMarks.Swap swap) =>
        [.. swap.Pieces.Select((p, i) => p.Object is not null && _drawn.TryGetValue((swap.Start, i), out var drawn) ? (p, drawn.Control, drawn.Words) : (p, null, p.Text))];

    private void Read()
    {
        var text = _editor.Document;
        var view = _editor.TextArea.TextView;
        _marks = _find(text.Text, _page);
        // A picture or a formula already there is taken again, each in one place.
        var before = _drawn.Values.ToList();
        _drawn = [];
        foreach (var swap in _marks.Swaps)
            for (var i = 0; i < swap.Pieces.Count; i++)
            {
                if (swap.Pieces[i].Object is not { } inline) continue;
                var written = $"{i} {text.GetText(swap.Start, swap.End - swap.Start)}";
                if (before.FindIndex(d => d.Written == written) is >= 0 and var same)
                {
                    _drawn[(swap.Start, i)] = before[same];
                    before.RemoveAt(same);
                }
                else
                {
                    var (control, words) = _draw(inline);
                    _drawn[(swap.Start, i)] = (written, control, control is null ? words : "\uFFFC");
                }
            }
        _prefixes.Clear();
        foreach (var (at, length) in _marks.Prefixes) _prefixes[at] = length;

        // Lines drawn as part of the one above take no place of their own. Renewed on every change:
        // a line joined and not collapsed, or the other way round, can't be laid out.
        foreach (var section in _collapsed) section.Uncollapse();
        _collapsed.Clear();
        _joined.Clear();
        var first = text.Lines[0];
        foreach (var end in _marks.Joined)
        {
            var line = text.GetLineByOffset(end);
            if (line.PreviousLine is not { } above || !_joined.Contains(above.EndOffset)) first = line;
            if (first.Length <= VisualLine.LENGTH_LIMIT) _joined.Add(end); // past it the editor asks no generator
        }
        for (var line = text.Lines[0]; line is not null; line = line.NextLine)
        {
            if (!_joined.Contains(line.EndOffset)) continue;
            var last = line.NextLine;
            while (_joined.Contains(last.EndOffset)) last = last.NextLine;
            _collapsed.Add(view.CollapseLines(line.NextLine, last));
            line = last;
        }
        (_hidden, _swapped) = Hidden();
        view.Redraw(); // a mark typed on one line can change the look of others
    }

    private void HideMarks()
    {
        if (_pressed) return;
        var (hidden, swapped) = Hidden();
        if (hidden.SequenceEqual(_hidden) && swapped.SequenceEqual(_swapped)) return;
        (_hidden, _swapped) = (hidden, swapped);
        _editor.TextArea.TextView.Redraw();
    }

    private (List<(int Start, int Length)> Hidden, List<LiveMarks.Swap> Swapped) Hidden()
    {
        var (from, to) = _editor.SelectionLength > 0
            ? (_editor.SelectionStart, _editor.SelectionStart + _editor.SelectionLength) : (_editor.CaretOffset, _editor.CaretOffset);
        return ([.. _marks.Runs.Where(r => to < r.Start || from > r.End)
                .SelectMany(r => new[] { (Start: r.Start, Length: r.TextStart - r.Start), (Start: r.TextEnd, Length: r.End - r.TextEnd) })
                .Where(m => m.Length > 0).Order()],
            // One character for one, as in it’s, stays: the words would stir at each.
            [.. _marks.Swaps.Where(s => to < s.Start || from > s.End || s.End - s.Start == 1 && s.Pieces is [{ Text.Length: 1 }])]);
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        var next = _hidden.Find(m => m.Start >= startOffset) is { Length: > 0 } mark ? mark.Start : int.MaxValue;
        if (_swapped.Find(s => s.Start >= startOffset) is { End: > 0 } swap) next = Math.Min(next, swap.Start);
        foreach (var end in _joined)
            if (end >= startOffset) next = Math.Min(next, end);
        foreach (var start in _prefixes.Keys)
            if (start >= startOffset) next = Math.Min(next, start);
        return next == int.MaxValue ? -1 : next;
    }

    public override VisualLineElement? ConstructElement(int offset) =>
        _hidden.Find(m => m.Start == offset) is { Length: > 0 } mark ? new HiddenMark(mark.Length)
        : _swapped.Find(s => s.Start == offset) is { End: > 0 } swap ? Parts(swap) is var parts && parts.Sum(p => p.Words.Length) is > 0 and var columns
            ? new Swapped(parts, columns, swap.End - swap.Start) : new HiddenMark(swap.End - swap.Start)
        : _joined.Contains(offset) && CurrentContext.Document.GetLineByOffset(offset) is var line
            ? new JoinedLine(line.DelimiterLength + _prefixes.GetValueOrDefault(line.EndOffset + line.DelimiterLength))
        : _prefixes.TryGetValue(offset, out var length) ? new HiddenPrefix(length)
        : null;

    /// <summary>A mark that takes no room, with a stop for the caret on each side.</summary>
    private class HiddenMark(int length) : VisualLineElement(1, length)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new Nothing(TextRunProperties);

        private sealed class Nothing(TextRunProperties properties) : DrawableTextRun
        {
            public override Size Size => new(-0.0001, 0); // of no width, one that ends right at the edge goes to the next line
            // That of the words around it: it moves no line.
            public override double Baseline =>
                properties.Typeface.GlyphTypeface.Metrics is var font ? -font.Ascent * properties.FontRenderingEmSize / font.DesignEmHeight : 0;
            public override int Length => 1;
            public override TextRunProperties Properties => properties;
            public override void Draw(DrawingContext drawingContext, Point origin) { }
        }
    }

    /// <summary>What a line starts with that the page leaves out: the caret never stands before it.</summary>
    private sealed class HiddenPrefix(int length) : HiddenMark(length)
    {
        public override int GetNextCaretPosition(int visualColumn, LogicalDirection direction, CaretPositioningMode mode)
        {
            var after = VisualColumn + VisualLength;
            return (direction == LogicalDirection.Forward ? visualColumn < after : visualColumn > after) ? after : -1;
        }
    }

    /// <summary>What the page shows in place of what is written, with a stop for the caret on each side.</summary>
    private sealed class Swapped(List<(LiveMarks.Piece Piece, Control? Control, string Words)> parts, int columns, int length) : VisualLineElement(columns, length)
    {
        public List<(LiveMarks.Piece Piece, Control? Control, string Words)> Parts => parts;

        /// <summary>The look of each part, on top of what the words around give it.</summary>
        public Action<VisualLineElementTextRunProperties, InlineLayout>? Give { get; set; }

        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            var at = startVisualColumn - VisualColumn;
            foreach (var (piece, control, words) in parts)
            {
                if (at >= words.Length)
                {
                    at -= words.Length;
                    continue;
                }
                var look = TextRunProperties.Clone();
                foreach (var inline in piece.Looks) Give?.Invoke(look, inline);
                return control is not null ? new InlineObjectRun(1, look, control) : new TextCharacters(words.AsMemory(at), look);
            }
            return new TextEndOfLine(); // past its columns: never asked for
        }
    }

    /// <summary>A line break shown as a space.</summary>
    private sealed class JoinedLine(int length) : VisualLineElement(1, length)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context) => new TextCharacters(" ", TextRunProperties);
        public override bool IsWhitespace(int visualColumn) => true;
    }

    [GeneratedRegex(@"^\w+:[^\s\[]*\[(?<words>.+)\]$", RegexOptions.Singleline)]
    private static partial Regex Macro();

    /// <summary>The words as the page draws them, their marks in a colour of their own.</summary>
    private sealed class Look(LiveText live, AvaloniaRenderTheme page, IBrush marks) : ColorizingTransformer
    {
        protected override void Colorize(ITextRunConstructionContext context)
        {
            var line = context.VisualLine;
            var (from, to) = (line.StartOffset, line.LastDocumentLine.EndOffset);
            foreach (var run in live._marks.Runs)
            {
                Change(run.TextStart, run.TextEnd, words => Give(words, run.Look));
                Change(run.Start, run.TextStart, mark => mark.SetForegroundBrush(marks));
                Change(run.TextEnd, run.End, mark => mark.SetForegroundBrush(marks));
            }
            foreach (var element in line.Elements.OfType<Swapped>()) element.Give = Give;
            foreach (var swap in live._marks.Swaps)
            {
                if (swap.End - swap.Start < 2 || live._swapped.Contains(swap)) continue;
                // The words of a footnote are words.
                var words = Macro().Match(live._editor.Document.GetText(swap.Start, swap.End - swap.Start)) is { Success: true } macro ? macro.Groups["words"] : null;
                var (open, close) = words is null ? (swap.End, swap.End) : (swap.Start + words.Index, swap.Start + words.Index + words.Length);
                Change(swap.Start, open, mark => mark.SetForegroundBrush(marks));
                Change(close, swap.End, mark => mark.SetForegroundBrush(marks));
            }

            void Change(int start, int end, Action<VisualLineElementTextRunProperties> change)
            {
                (start, end) = (Math.Max(start, from), Math.Min(end, to));
                if (start < end)
                    ChangeVisualElements(line.GetVisualColumn(start - from), line.GetVisualColumn(end - from), e => change(e.TextRunProperties));
            }
        }

        private void Give(VisualLineElementTextRunProperties words, InlineLayout look)
        {
            var face = words.Typeface;
            switch (look)
            {
                case BoldRun:
                    words.SetTypeface(new Typeface(face.FontFamily, face.Style, FontWeight.Bold));
                    break;
                case ItalicRun:
                    words.SetTypeface(new Typeface(face.FontFamily, FontStyle.Italic, face.Weight));
                    break;
                case MonoRun:
                    words.SetTypeface(new Typeface(page.MonospaceFont, face.Style, face.Weight));
                    break;
                case SuperscriptRun or SubscriptRun:
                    words.SetFontRenderingEmSize(page.SubSuperscriptFontSize); // on the line itself, as Avalonia draws the page's
                    break;
                case LinkRun:
                    words.SetForegroundBrush(page.LinkBrush);
                    words.SetTextDecorations(TextDecorations.Underline);
                    break;
                case UnderlineRun:
                    words.SetTextDecorations(TextDecorations.Underline);
                    break;
                case StrikethroughRun:
                    words.SetTextDecorations(TextDecorations.Strikethrough);
                    break;
                case KeyboardRun or StemRun:
                    words.SetTypeface(new Typeface(page.MonospaceFont, face.Style, face.Weight));
                    if (look is KeyboardRun) words.SetBackgroundBrush(page.CodeBlockBackground);
                    break;
                case HighlightRun:
                    words.SetBackgroundBrush(page.HighlightBackground);
                    words.SetForegroundBrush(page.HighlightForeground);
                    break;
            }
        }
    }
}
