using System.Globalization;
using System.Text.RegularExpressions;
using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>
/// The parser's problems, known by their English words: said in the interface language, with advice
/// for the common ones. The parser gives no codes, so ParserMessagesTests makes each problem with the
/// parser itself: a new wording fails there, and until it is known here it is shown as the parser gave it.
/// </summary>
public static class ParserMessages
{
    // The English words, the text that says them in the interface language (its {0}, {1}... are the
    // groups), and the advice. Few matches each: compiling them costs more, at startup.
    private sealed record Kind(Regex English, string Text, string? Hint = null, bool Unprovoked = false);

    private static readonly Kind[] Kinds =
    [
        new(new(@"^Unclosed delimited block starting at line (\d+)$"), nameof(Strings.ParserUnclosedBlock), nameof(Strings.HintUnclosedBlock)),
        new(new(@"^Unclosed fenced code block starting at line (\d+)$"), nameof(Strings.ParserUnclosedFence), nameof(Strings.HintUnclosedFence)),
        new(new(@"^Unclosed \$\$ stem block starting at line (\d+)$"), nameof(Strings.ParserUnclosedStem), nameof(Strings.HintUnclosedBlock)),
        new(new(@"^Unclosed table starting at line (\d+)$"), nameof(Strings.ParserUnclosedTable), nameof(Strings.HintUnclosedBlock)),
        new(new(@"^Unclosed block comment starting at line (\d+)$"), nameof(Strings.ParserUnclosedComment), nameof(Strings.HintUnclosedComment)),
        new(new(@"^Unclosed front matter: opening --- found but no closing --- delimiter$"), nameof(Strings.ParserUnclosedFrontMatter), nameof(Strings.HintUnclosedFrontMatter)),
        new(new(@"^Duplicate anchor ID '(.*)'$"), nameof(Strings.ParserDuplicateAnchor), nameof(Strings.HintDuplicateAnchor)),
        new(new(@"^Unknown block macro '(.*)'$"), nameof(Strings.ParserUnknownMacro), nameof(Strings.HintUnknownMacro)),
        new(new(@"^Malformed attribute entry: '(.*)'$"), nameof(Strings.ParserMalformedAttribute), nameof(Strings.HintMalformedAttribute)),
        new(new(@"^Attribute value is longer than (\d+) characters once its references are expanded; the references are kept as written$"), nameof(Strings.ParserLongAttribute)),
        // The two table problems have their own advice, from the cells: DocumentDiagnostic.Hint.
        new(new(@"^Table ended with an incomplete row: expected (\d+) cell\(s\) but found (\d+); dropping the incomplete row$"), nameof(Strings.ParserIncompleteRow)),
        new(new(@"^A cell spans (\d+) rows, but the table has only (\d+) row\(s\) from it: the span runs (\d+) row\(s\) past the end$"), nameof(Strings.ParserSpanPastEnd)),
        new(new(@"^Unexpected endif directive without matching ifdef/ifndef/ifeval$"), nameof(Strings.ParserStrayEndif), nameof(Strings.HintStrayEndif)),
        new(new(@"^Conditional nesting depth exceeded \((\d+)\) at line (\d+)$"), nameof(Strings.ParserDeepConditional)),
        new(new(@"^Unclosed conditional directive \(missing endif::\[\]\)$"), nameof(Strings.ParserUnclosedConditional), nameof(Strings.HintUnclosedConditional)),
        new(new(@"^Include disabled by safe mode \((.*)\): (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeSafeMode)),
        new(new(@"^Include attributes not supported: \[(.*)\] \(line (\d+)\)$"), nameof(Strings.ParserIncludeAttributes)),
        new(new(@"^URL includes not allowed \(AllowUriRead is false\): (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeUrl)),
        new(new(@"^Maximum include depth \((\d+)\) exceeded at line (\d+)$"), nameof(Strings.ParserIncludeDepth)),
        // The app reads no includes from the web.
        new(new(@"^Failed to fetch URL include: (.*) — (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeFetch), Unprovoked: true),
        new(new(@"^Undefined attribute reference in include path: (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeUndefined)),
        new(new(@"^Include path outside base directory blocked by safe mode: (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeOutside)),
        new(new(@"^Circular include detected: (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeCircular)),
        new(new(@"^Include file not found: (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeNotFound), nameof(Strings.HintIncludeNotFound)),
        new(new(@"^Failed to read include file: (.*) — (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeUnreadable)),
        new(new(@"^Both tag/tags and lines attributes specified; lines ignored \(line (\d+)\)$"), nameof(Strings.ParserIncludeTagsAndLines)),
        new(new(@"^Tag\(s\) not found in included file: (.*) \(line (\d+)\)$"), nameof(Strings.ParserIncludeTagNotFound)),
    ];

    // Why the app's own include reader refused a file, said in the message as given.
    private static readonly Dictionary<string, string> Reasons = new()
    {
        [LocalIncludeReader.NetworkNotRead] = nameof(Strings.ParserReasonNetwork),
        [LocalIncludeReader.OutsideNotRead] = nameof(Strings.ParserReasonOutside),
    };

    internal static int Count => Kinds.Length;

    /// <summary>The kinds no test can make the parser give.</summary>
    internal static IEnumerable<int> Unprovoked => Enumerable.Range(0, Kinds.Length).Where(i => Kinds[i].Unprovoked);

    /// <summary>The kind of problem <paramref name="english"/> is, named by its text's key; null for words the app does not know.</summary>
    internal static string? KindOf(string english) => Known(english) is >= 0 and var i ? Kinds[i].Text : null;

    /// <summary>Which kind of problem <paramref name="english"/> is; -1 for words the app does not know.</summary>
    internal static int Known(string english) => Array.FindIndex(Kinds, k => k.English.IsMatch(english));

    /// <summary><paramref name="english"/> in the interface language; as it is when the app does not know it.</summary>
    public static string Text(string english) =>
        Known(english) is >= 0 and var i ? Say(Kinds[i].Text, Kinds[i].English.Match(english)) : english;

    /// <summary>What to do about the problem, or null when there is no advice for it.</summary>
    public static string? Hint(string english) =>
        Known(english) is >= 0 and var i && Kinds[i].Hint is { } hint ? Say(hint, Kinds[i].English.Match(english)) : null;

    private static string Say(string key, Match words) =>
        string.Format(CultureInfo.CurrentCulture, Strings.ResourceManager.GetString(key, Strings.Culture)!,
            [.. words.Groups.Values.Skip(1).Select(g => (object)(Reasons.TryGetValue(g.Value, out var reason)
                ? Strings.ResourceManager.GetString(reason, Strings.Culture)! : g.Value))]);
}
