using System.Text.RegularExpressions;

namespace Ascolotl.Core.Editing;

/// <summary>
/// The bold and italic words of a line of source, for an open block to show them as the page does.
/// </summary>
// ponytail: one line at a time, by its marks: bold over two lines, inside a word, or over 500 characters stays plain.
public static partial class InlineEmphasis
{
    /// <param name="Start">Where the opening mark starts.</param>
    /// <param name="Length">The whole run, its marks included.</param>
    /// <param name="Mark">The length of the mark at each end.</param>
    public readonly record struct Span(int Start, int Length, int Mark, bool Bold, bool Italic);

    public static IEnumerable<Span> Find(string line, bool markdown)
    {
        foreach (Match m in Emphasis().Matches(line))
        {
            if (m.Groups["mark"] is not { Success: true } mark) continue; // code: its marks are text
            var italic = markdown ? mark.Length != 2 : mark.Value[0] == '_';
            yield return new Span(m.Index, m.Length, mark.Length, Bold: markdown ? mark.Length > 1 : !italic, italic);
            var text = m.Groups["text"];
            foreach (var inner in Find(text.Value, markdown))
                yield return inner with { Start = text.Index + inner.Start };
        }
    }

    [GeneratedRegex(@"`[^`]+`|(?<![\w\\*_])(?<mark>\*{1,3}|_{1,3})(?=[^\s*_])(?<text>.{1,500}?)(?<=[^\s\\])\k<mark>(?![\w*_])")]
    private static partial Regex Emphasis();
}
