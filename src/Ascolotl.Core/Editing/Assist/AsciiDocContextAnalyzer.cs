using AdocNet.Parser;

namespace Ascolotl.Core.Editing.Assist;

/// <summary>
/// Classifies the caret position into an <see cref="AssistQuery"/> using
/// line-oriented heuristics. AsciiDoc's block grammar is line-based, so a full
/// parse isn't needed to know whether the caret is at block level, inside a
/// block attribute list, in an attribute reference, or in inline prose.
/// </summary>
public static class AsciiDocContextAnalyzer
{
    private static bool IsWordChar(char c) =>
        char.IsLetterOrDigit(c) || c == '_' || c == '-';

    public static AssistQuery Analyze(string? text, int caretOffset)
    {
        text ??= string.Empty;
        caretOffset = Math.Clamp(caretOffset, 0, text.Length);

        // Current line prefix (from line start up to the caret).
        var lineStart = caretOffset;
        while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;

        // No completion inside verbatim blocks (listing/literal/passthrough),
        // where the content is reproduced as-is and a tab is a real, meaningful
        // tab — not a completion trigger.
        if (AsciiDocBlocks.IsInsideVerbatim(text, lineStart))
            return new AssistQuery(AssistContextKind.None, string.Empty, caretOffset, caretOffset, string.Empty);

        var prefix = text[lineStart..caretOffset];

        // Trailing identifier the user is typing.
        var w = prefix.Length;
        while (w > 0 && IsWordChar(prefix[w - 1])) w--;
        var word = prefix[w..];
        var replaceStart = lineStart + w;
        var lead = prefix[..w];

        // Attribute reference: the char immediately before the word is '{'.
        if (lead.EndsWith('{'))
            return new AssistQuery(AssistContextKind.AttributeReference, word, replaceStart, caretOffset, lead);

        // Cross-reference: the word follows "<<".
        if (lead.EndsWith("<<"))
            return new AssistQuery(AssistContextKind.CrossReference, word, replaceStart, caretOffset, lead);

        // Block attribute list: an unclosed '[' on this line, and only
        // whitespace before it (so we don't fire inside a macro's brackets like
        // link:url[…]).
        var open = prefix.LastIndexOf('[');
        var close = prefix.LastIndexOf(']');
        if (open >= 0 && open > close && prefix[..open].Trim().Length == 0)
            return new AssistQuery(AssistContextKind.AttributeList, word, replaceStart, caretOffset, lead);

        if (Emoji.NameIn(prefix) is { } name)
            return new AssistQuery(AssistContextKind.Emoji, name, caretOffset - name.Length, caretOffset, prefix[..^name.Length]);

        // Block level: nothing but whitespace before the word.
        if (lead.Trim().Length == 0)
            return new AssistQuery(AssistContextKind.BlockStart, word, replaceStart, caretOffset, lead);

        return new AssistQuery(AssistContextKind.Inline, word, replaceStart, caretOffset, lead);
    }

    /// <summary>
    /// True when the caret sits between a table's <c>|===</c> delimiters, on a blank
    /// line between rows too, and before the closing one is typed. Used to drive table
    /// smart-typing (Tab → new cell, Enter → new row) and the status-bar hint.
    /// </summary>
    public static bool IsInsideTable(string? text, int caretOffset)
    {
        text ??= string.Empty;
        caretOffset = Math.Clamp(caretOffset, 0, text.Length);
        var caretLineStart = caretOffset == 0 ? 0 : text.LastIndexOf('\n', caretOffset - 1) + 1;
        var caretLineEnd = text.IndexOf('\n', caretOffset);
        if (caretLineEnd < 0) caretLineEnd = text.Length;
        if (IsTableFence(text.AsSpan(caretLineStart, caretLineEnd - caretLineStart).Trim()))
            return false; // a fence line has its own hint

        var inside = false;
        var i = 0;
        while (i < caretLineStart)
        {
            var end = text.IndexOf('\n', i);
            if (end < 0) end = text.Length;
            if (IsTableFence(text.AsSpan(i, end - i).Trim())) inside = !inside;
            i = end + 1;
        }
        return inside;
    }

    /// <summary>A table delimiter line: <c>|===</c> (or more '=').</summary>
    public static bool IsTableFence(ReadOnlySpan<char> trimmed)
        => trimmed.Length >= 4 && trimmed[0] == '|' && trimmed[1..].IndexOfAnyExcept('=') < 0;
}
