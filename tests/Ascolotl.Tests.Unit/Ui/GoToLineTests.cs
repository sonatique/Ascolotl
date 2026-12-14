using Ascolotl.App.Views;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class GoToLineTests
{
    [Theory]
    [InlineData("12", 5, 50, 12, 1)]
    [InlineData("12:5", 5, 50, 12, 5)]
    [InlineData(" 7 ", 5, 50, 7, 1)]
    [InlineData("+10", 5, 50, 15, 1)]
    [InlineData("-5", 8, 50, 3, 1)]
    [InlineData("+100", 45, 50, 50, 1)]
    [InlineData("-100", 3, 50, 1, 1)]
    [InlineData("999", 5, 50, 50, 1)]
    public void ReadsALineAColumnAndAMove(string text, int current, int max, int line, int column)
    {
        Assert.True(GoToLineDialog.TryRead(text, current, max, out var readLine, out var readColumn));
        Assert.Equal(line, readLine);
        Assert.Equal(column, readColumn);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12:")]
    [InlineData("12:x")]
    [InlineData("12:0")]
    public void LeavesTheWindowOpen_ForAnEntryItCannotRead(string text)
    {
        Assert.False(GoToLineDialog.TryRead(text, 5, 50, out _, out _));
    }
}
