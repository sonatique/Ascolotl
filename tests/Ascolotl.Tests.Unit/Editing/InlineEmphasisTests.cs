using Ascolotl.Core.Editing;

namespace Ascolotl.Tests.Unit.Editing;

public sealed class InlineEmphasisTests
{
    /// <summary>Each run as "[its source]", after b for bold and i for italic.</summary>
    private static string Found(string line, bool markdown) =>
        string.Join(' ', InlineEmphasis.Find(line, markdown)
            .Select(s => $"{(s.Bold ? "b" : "")}{(s.Italic ? "i" : "")}[{line.Substring(s.Start, s.Length)}]"));

    [Theory]
    [InlineData("A *bold* and _slanted_ word", "b[*bold*] i[_slanted_]")]
    [InlineData("**B**old", "")]
    [InlineData("*bold _both_*", "b[*bold _both_*] i[_both_]")]
    [InlineData("2 * 3 * 4", "")]
    [InlineData("snake_case_name", "")]
    [InlineData("`*code*` *b*", "b[*b*]")]
    [InlineData("* item *b*", "b[*b*]")]
    [InlineData(@"\*no*", "")]
    public void AsciiDoc(string line, string expected) => Assert.Equal(expected, Found(line, markdown: false));

    [Theory]
    [InlineData("A **bold** and *slanted* or _so_", "b[**bold**] i[*slanted*] i[_so_]")]
    [InlineData("***both***", "bi[***both***]")]
    [InlineData("**bold *both***", "b[**bold *both***] i[*both*]")]
    [InlineData("__bold__", "b[__bold__]")]
    [InlineData("- item *i*", "i[*i*]")]
    [InlineData("**", "")]
    public void Markdown(string line, string expected) => Assert.Equal(expected, Found(line, markdown: true));
}
