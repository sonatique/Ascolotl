using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Ascolotl.Core.Spelling;

/// <summary>
/// The prose words of a document's source, the ones worth a spell check: not its code blocks,
/// formulas, comments, attribute entries and lines, URLs, inline code, macro targets, attribute references
/// or HTML, nor words with digits, underscores, capitals inside (camelCase) or all in capitals.
/// </summary>
// ponytail: a line scanner, not the parser: a construct it doesn't know is checked as prose.
public static partial class SpellingWords
{
    public static List<(int Start, int Length)> Find(string text, bool markdown)
    {
        var words = new List<(int, int)>();
        string? fence = null;      // the delimiter of the verbatim or comment block we're in
        var frontMatter = false;
        var stemStyle = false;     // the line before was [stem], [latexmath] or [asciimath]
        var lineStart = 0;

        var buffer = ArrayPool<char>.Shared.Rent(256);
        try
        {
            for (var n = 0; lineStart <= text.Length; n++)
            {
                var end = text.IndexOf('\n', lineStart);
                if (end < 0) end = text.Length;

                var line = text.AsSpan(lineStart, end - lineStart);
                if (line.Length > 0 && line[^1] == '\r') line = line[..^1];
                var trimmed = line.Trim();

                if (fence is not null)
                {
                    if (fence == "```"
                            ? trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)
                            : trimmed.SequenceEqual(fence))
                        fence = null;
                }
                else if (frontMatter)
                    frontMatter = !trimmed.SequenceEqual("---");
                else if (markdown && n == 0 && trimmed.SequenceEqual("---"))
                    frontMatter = true;
                else if (Fence(trimmed, markdown) is { } opened)
                    fence = opened;
                else if (stemStyle && trimmed.SequenceEqual("--")) // an open block holding a formula
                    fence = "--";
                else if (!SkippedLine(line, trimmed, markdown))
                {
                    if (line.Length > buffer.Length)
                    {
                        ArrayPool<char>.Shared.Return(buffer);
                        buffer = ArrayPool<char>.Shared.Rent(line.Length);
                    }
                    var length = Mask(line, markdown, buffer);
                    Tokenize(lineStart, buffer.AsSpan(0, length), words);
                }

                stemStyle = !markdown && IsStemStyle(trimmed);
                lineStart = end + 1;
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
        return words;
    }

    private static readonly ConditionalWeakTable<string, WordCache> Cache = new();

    public static IReadOnlyList<(int Start, int Length)> FindCached(string text, bool markdown)
        => Cache.GetValue(text, t => new WordCache(t)).For(markdown);

    /// <summary>The words worth a check in text as shown, without markup: URLs and emails left out.</summary>
    public static List<(int Start, int Length)> InShownText(string text)
    {
        var words = new List<(int, int)>();
        if (text.Length == 0) return words;

        var buffer = ArrayPool<char>.Shared.Rent(text.Length);
        try
        {
            text.AsSpan().CopyTo(buffer);
            var span = buffer.AsSpan(0, text.Length);
            if (span.IndexOf(':') >= 0 || span.IndexOf('w') >= 0)
            {
                foreach (var m in Url().EnumerateMatches(span))
                    span.Slice(m.Index, m.Length).Fill(' ');
            }
            if (span.IndexOf('@') >= 0)
            {
                foreach (var m in Email().EnumerateMatches(span))
                    span.Slice(m.Index, m.Length).Fill(' ');
            }
            Tokenize(0, span, words);
            return words;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer);
        }
    }

    private static readonly ConditionalWeakTable<string, CachedWords> ShownCache = new();

    public static IReadOnlyList<(int Start, int Length)> InShownTextCached(string text)
        => ShownCache.GetValue(text, t => new CachedWords(() => InShownText(t))).Value;

    private sealed class CachedWords(Func<List<(int Start, int Length)>> create)
    {
        public IReadOnlyList<(int Start, int Length)> Value { get; } = create();
    }

    private sealed class WordCache(string text)
    {
        private readonly Lazy<List<(int Start, int Length)>> _asciiDoc = new(() => Find(text, false));
        private readonly Lazy<List<(int Start, int Length)>> _markdown = new(() => Find(text, true));

        public IReadOnlyList<(int Start, int Length)> For(bool markdown) => markdown ? _markdown.Value : _asciiDoc.Value;
    }

    /// <summary>A line opening a block whose content isn't prose: what closes it.</summary>
    private static string? Fence(ReadOnlySpan<char> trimmed, bool markdown)
    {
        if (trimmed.SequenceEqual("$$")) return "$$"; // a formula
        if (trimmed.StartsWith("```", StringComparison.Ordinal)
            || markdown && trimmed.StartsWith("~~~", StringComparison.Ordinal))
            return "```";
        if (markdown) return null;
        return trimmed.Length >= 4 && trimmed[0] is '-' or '.' or '+' or '/' && trimmed.IndexOfAnyExcept(trimmed[0]) < 0
            ? trimmed.ToString()
            : null;
    }

    private static bool IsStemStyle(ReadOnlySpan<char> trimmed)
    {
        static bool Has(ReadOnlySpan<char> t, string prefix)
            => t.StartsWith(prefix, StringComparison.Ordinal)
               && (t.Length == prefix.Length || !char.IsLetterOrDigit(t[prefix.Length]) && t[prefix.Length] != '_');
        return Has(trimmed, "[stem") || Has(trimmed, "[latexmath") || Has(trimmed, "[asciimath");
    }

    private static bool SkippedLine(ReadOnlySpan<char> line, ReadOnlySpan<char> trimmed, bool markdown)
    {
        if (trimmed.Length == 0) return true;
        if (markdown)
            return line.Length > 0 && line[0] == '\t' || line.StartsWith("    ", StringComparison.Ordinal); // indented code
        return trimmed.StartsWith("//", StringComparison.Ordinal)             // a comment
            || trimmed[0] == ':' && AttributeEntry().IsMatch(trimmed)        // :name: value
            || trimmed[0] == '[' && trimmed[^1] == ']'                       // [source,python], [[id]]
            || BlockMacro().IsMatch(trimmed);                                // image::, include::
    }

    /// <summary>The line with what isn't prose blanked out, its length and places kept.</summary>
    private static int Mask(ReadOnlySpan<char> line, bool markdown, char[] buffer)
    {
        line.CopyTo(buffer);
        var chars = buffer.AsSpan(0, line.Length);

        static void Blank(ReadOnlySpan<char> text, Span<char> chars, Regex pattern)
        {
            foreach (var m in pattern.EnumerateMatches(text))
                chars.Slice(m.Index, m.Length).Fill(' ');
        }

        static void BlankGroup(ReadOnlySpan<char> text, Span<char> chars, Regex pattern, int group)
        {
            // EnumerateMatches does not expose groups, so the one grouped pattern runs apart.
            foreach (Match m in pattern.Matches(text.ToString()))
            {
                var g = m.Groups[group];
                if (g.Success) chars.Slice(g.Index, g.Length).Fill(' ');
            }
        }

        if (line.IndexOf(':') >= 0 || line.IndexOf('w') >= 0) Blank(line, chars, Url());
        if (line.IndexOf('@') >= 0) Blank(line, chars, Email());
        if (line.IndexOf('`') >= 0) Blank(line, chars, InlineCode());
        if (line.IndexOf('$') >= 0)
        {
            Blank(line, chars, DisplayMath());             // $$…$$
            if (markdown) Blank(line, chars, InlineMath());
        }
        if (markdown)
        {
            if (line.IndexOf('<') >= 0) Blank(line, chars, Html()); // in AsciiDoc, <<id,text>> is a cross reference
            if (line.IndexOf(']') >= 0) Blank(line, chars, MarkdownLinkTarget());
        }
        else
        {
            if (line.IndexOf(':') >= 0 || line.IndexOf('[') >= 0)
            {
                Blank(line, chars, WholeMacro());          // kbd:[Ctrl+C], pass:[…], stem:[…]
                Blank(line, chars, MacroTarget());         // link:target[ and xref:id[: the text in [] stays
            }
            if (line.IndexOf('{') >= 0) Blank(line, chars, AttributeReference()); // {name}
            if (line.IndexOf('[') >= 0) Blank(line, chars, Anchor());              // [[id]], [#id]
            if (line.IndexOf('<') >= 0) BlankGroup(line, chars, CrossReference(), 1); // <<id, of <<id,text>>
            if (line.IndexOf('+') >= 0) Blank(line, chars, Passthrough());         // +text+
        }
        return line.Length;
    }

    private static void Tokenize(int lineStart, ReadOnlySpan<char> masked, List<(int, int)> words)
    {
        for (var i = 0; i < masked.Length;)
        {
            if (!IsWordChar(masked[i])) { i++; continue; }
            var start = i;
            while (i < masked.Length && (IsWordChar(masked[i]) || masked[i] is '\'' or '’' && i + 1 < masked.Length && char.IsLetter(masked[i + 1]) && i > start))
                i++;
            var word = masked.Slice(start, i - start);
            if (Checkable(word)) words.Add((lineStart + start, i - start));
        }
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool Checkable(ReadOnlySpan<char> word)
    {
        if (word.Length < 2) return false;
        var upper = 0;
        foreach (var c in word)
        {
            if (char.IsDigit(c) || c == '_') return false;
            if (char.IsUpper(c)) upper++;
        }
        if (upper == word.Length) return false;                        // NOTE, HTML
        return !(upper > 1 || upper == 1 && !char.IsUpper(word[0]));   // camelCase, iPhone
    }

    [GeneratedRegex(@"^:!?[\w-]+!?:")] private static partial Regex AttributeEntry();
    [GeneratedRegex(@"^(image|include|video|audio|toc|ifdef|ifndef|ifeval|endif)::")] private static partial Regex BlockMacro();
    [GeneratedRegex(@"\b(?:https?|ftp|file|mailto|irc):[^\s\[\]<>()]+|\bwww\.[^\s\[\]<>()]+", RegexOptions.IgnoreCase)] private static partial Regex Url();
    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")] private static partial Regex Email();
    [GeneratedRegex(@"`+[^`]*`+")] private static partial Regex InlineCode();
    [GeneratedRegex(@"</?[A-Za-z][^>]*>|<!--.*?-->")] private static partial Regex Html();
    [GeneratedRegex(@"\]\([^)]*\)|\]\[[^\]]*\]|<[a-z]+:[^>]+>")] private static partial Regex MarkdownLinkTarget();
    [GeneratedRegex(@"\b(?:kbd|btn|menu|pass|stem|latexmath|asciimath|indexterm2?|anchor):[^\[\s]*\[[^\]]*\]")] private static partial Regex WholeMacro();
    [GeneratedRegex(@"\b[a-z][\w-]*:{1,2}[^\s\[]*\[|\]")] private static partial Regex MacroTarget();
    [GeneratedRegex(@"\{[\w-]+\}")] private static partial Regex AttributeReference();
    [GeneratedRegex(@"\[\[[^\]]*\]\]|\[#[^\]]*\]")] private static partial Regex Anchor();
    [GeneratedRegex(@"(<<[^,>]*,?)[^>]*>>")] private static partial Regex CrossReference();
    [GeneratedRegex(@"\+\+?[^+]+\+\+?")] private static partial Regex Passthrough();
    [GeneratedRegex(@"\$\$.+?\$\$")] private static partial Regex DisplayMath();
    // Markdig's rule: no space just inside the $s, and no digit after the closing one ($5 and $10).
    [GeneratedRegex(@"(?<![\\$])\$(?=[^\s$])[^$]*?(?<=[^\s$\\])\$(?![\d$])")] private static partial Regex InlineMath();
}
