using System.Text.RegularExpressions;

namespace Ascolotl.Core.Editing;

/// <summary>The box of a checklist item, in AsciiDoc (<c>* [x]</c>) and Markdown (<c>- [ ]</c>).</summary>
public static partial class Checkbox
{
    /// <summary>Where the mark between the brackets is on <paramref name="line"/>, and the one that turns it
    /// over: ticked or not. Null for a line with no box.</summary>
    public static (int At, char Mark)? Toggled(string line)
        => Box().Match(line) is { Success: true } m && m.Groups["mark"] is var mark
            ? (mark.Index, mark.Value == " " ? 'x' : ' ') : null;

    // The item may sit in a quote, or be the first of a list inside an item: "> - [ ]", "- - [ ]".
    [GeneratedRegex(@"^[\s>]*(?:(?:[-+]|\*+|\.+|\d+[.)])\s+)+\[(?<mark>[ xX*])\]\s")]
    private static partial Regex Box();
}
