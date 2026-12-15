using Ascolotl.Core.Editing;

namespace Ascolotl.Tests.Unit.Editing;

public sealed class CheckboxTests
{
    [Theory]
    [InlineData("* [ ] one", "* [x] one")]
    [InlineData("** [*] one", "** [ ] one")]
    [InlineData("- [x] one\r", "- [ ] one\r")]
    [InlineData("  - [X] one", "  - [ ] one")]
    [InlineData("1. [ ] one", "1. [x] one")]
    [InlineData(".. [ ] one", ".. [x] one")]
    [InlineData("> - [ ] a [ ] b", "> - [x] a [ ] b")]
    [InlineData("+ [ ] one", "+ [x] one")]
    public void TurnsOver(string line, string expected)
    {
        var (at, mark) = Checkbox.Toggled(line)!.Value;
        Assert.Equal(expected, line.Remove(at, 1).Insert(at, mark.ToString()));
    }

    [Theory]
    [InlineData("one [ ] two")]
    [InlineData("* one [ ] two")]
    [InlineData("* [y] one")]
    [InlineData("[ ] one")]
    [InlineData("* [x](link)")]
    [InlineData("")]
    public void NoBox(string line) => Assert.Null(Checkbox.Toggled(line));
}
