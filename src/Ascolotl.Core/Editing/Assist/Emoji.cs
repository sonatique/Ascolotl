using System.Text.RegularExpressions;
using Markdig.Extensions.Emoji;

namespace Ascolotl.Core.Editing.Assist;

/// <summary>The emoji to insert, by their names on GitHub: <c>:smile:</c> typed gives the character, which every format keeps.</summary>
public static partial class Emoji
{
    // Those most used come first; the rest keep the table's order.
    private static readonly string[] Common =
    [
        "smile", "joy", "wink", "blush", "heart", "+1", "-1", "ok_hand", "clap", "wave", "pray", "thinking", "tada", "rocket", "fire", "star", "sparkles",
        "eyes", "bulb", "warning", "white_check_mark", "x", "bug", "memo", "pushpin", "lock", "key", "hammer_and_wrench", "package", "books", "link", "calendar",
    ];

    /// <summary>Every emoji. <c>ponytail:</c> English names alone, as GitHub, Slack and MarkText have them.</summary>
    public static IReadOnlyList<AssistItem> All { get; } = [.. EmojiMapping.GetDefaultEmojiShortcodeToUnicode()
        .Select(e => (Name: e.Key.Trim(':'), Shown: e.Value))
        .OrderBy(e => Array.IndexOf(Common, e.Name) is var at and >= 0 ? at : int.MaxValue)
        .Select(e => new AssistItem(e.Name, $"{e.Shown}  {e.Name}", e.Shown, $":{e.Name}:", AssistItemKind.Emoji))];

    /// <summary>The name being typed after a colon at the end of <paramref name="prefix"/>, the caret's line up to it; null for a colon of the text,
    /// as in <c>10:30</c> or <c>image:a.png</c>.</summary>
    public static string? NameIn(string prefix) => Typed().Match(prefix) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>The emoji of this name; null for none.</summary>
    public static string? Find(string name) => All.FirstOrDefault(i => i.Trigger == name)?.Snippet;

    [GeneratedRegex(@"(?<![^\s(*_|]):([A-Za-z0-9_+-]*)$")]
    private static partial Regex Typed();
}
