using AdocNet.Layout;
using AdocNet.Layout.Builders;
using AdocNet.Parser;
using Ascolotl.App.Views;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class LayoutEqualityTests
{
    private static IReadOnlyList<BlockLayout> Blocks(string source)
        => new LayoutBuilder().Build(AdocParser.Parse(source).Document).Children;

    [Fact]
    public void BlocksThatOnlyMoved_AreTheSame()
    {
        const string body = "* item\n+\nnested paragraph\n\nLast paragraph with *bold* and `code`.\n";
        var before = Blocks("Intro.\n\n" + body);
        var after = Blocks("Intro.\n\nAdded.\n\n" + body);

        Assert.True(LayoutEquality.Same(before[1], after[2])); // the list, with its nested paragraph
        Assert.True(LayoutEquality.Same(before[2], after[3]));
    }

    [Fact]
    public void EditedBlocks_AreNotTheSame()
    {
        Assert.False(LayoutEquality.Same(Blocks("Some text.")[0], Blocks("Some test.")[0]));
        Assert.False(LayoutEquality.Same(Blocks("Some *text*.")[0], Blocks("Some _text_.")[0]));
        Assert.False(LayoutEquality.Same(Blocks("== Title")[0], Blocks("=== Title")[0]));
        Assert.False(LayoutEquality.Same(Blocks("NOTE: Wet.")[0], Blocks(":note-caption: Hinweis\n\nNOTE: Wet.")[0]));
        Assert.False(LayoutEquality.Same(Blocks("[cols=\"<,<\"]\n|===\n| a | b\n|===")[0], Blocks("[cols=\"<,>\"]\n|===\n| a | b\n|===")[0]));
        Assert.False(LayoutEquality.Same(Blocks("An image:a.png[x,48] here.")[0], Blocks("An image:a.png[x,64] here.")[0]));
        Assert.False(LayoutEquality.Same(Blocks("[horizontal]\na:: b")[0], Blocks("[unknown123]\na:: b")[0]));
        const string code = "[source]\n----\nx // <1>\n----\n<1> ";
        Assert.False(LayoutEquality.Same(Blocks(code + "One.")[0], Blocks(code + "Two.")[0]));
    }

    [Fact]
    public void Formulas_MatchOnlyTheSameSource()
    {
        const string block = "[stem]\n++++\nx^2\n++++\n";
        Assert.True(LayoutEquality.Same(Blocks(block)[0], Blocks("Intro.\n\n" + block)[1]));
        Assert.False(LayoutEquality.Same(Blocks(block)[0], Blocks(block.Replace("x^2", "x^3"))[0]));
        Assert.True(LayoutEquality.Same(Blocks("Area stem:[a^2].")[0], Blocks("Area stem:[a^2].")[0]));
        Assert.False(LayoutEquality.Same(Blocks("Area stem:[a^2].")[0], Blocks("Area latexmath:[a^2].")[0]));
    }

    /// <summary>
    /// LayoutEquality must compare every property of every layout node: one it
    /// misses (say, added by an AdocNet update) would let a changed block keep
    /// its old preview. When this fails, compare the new data there, then list it here.
    /// </summary>
    [Fact]
    public void ComparesEveryLayoutProperty()
    {
        string[] compared =
        [
            "AdmonitionLayout.Blocks", "AdmonitionLayout.Caption", "AdmonitionLayout.Kind", "AdmonitionLayout.Source",
            "BoldRun.Children", "BoldRun.Source",
            "CalloutLayout.Inlines", "CalloutLayout.Line", "CalloutLayout.Number",
            "CodeBlockLayout.Callouts", "CodeBlockLayout.Language", "CodeBlockLayout.Source", "CodeBlockLayout.Text",
            "DescriptionItemLayout.Description", "DescriptionItemLayout.Term",
            "DescriptionListLayout.Items", "DescriptionListLayout.Source", "DescriptionListLayout.Style",
            "ExampleLayout.Blocks", "ExampleLayout.Source", "ExampleLayout.Title",
            "HeadingLayout.Inlines", "HeadingLayout.Level", "HeadingLayout.Source",
            "HighlightRun.Children", "HighlightRun.Source",
            "ImageLayout.Alignment", "ImageLayout.Alt", "ImageLayout.Height", "ImageLayout.Source", "ImageLayout.Target",
            "ImageLayout.Title", "ImageLayout.Width",
            "ImageRun.Alt", "ImageRun.Height", "ImageRun.Source", "ImageRun.Target", "ImageRun.Width",
            "ItalicRun.Children", "ItalicRun.Source",
            "KeyboardRun.Keys", "KeyboardRun.Source",
            "LineBreakRun.Source",
            "LinkRun.Children", "LinkRun.Href", "LinkRun.Source",
            "ListItemLayout.Blocks", "ListItemLayout.Checked", "ListItemLayout.Inlines", "ListItemLayout.Source",
            "ListLayout.Items", "ListLayout.Ordered", "ListLayout.Source",
            "MonoRun.Children", "MonoRun.Source",
            "PageBreakLayout.Source",
            "ParagraphLayout.Inlines", "ParagraphLayout.Source",
            "QuoteLayout.Attribution", "QuoteLayout.Blocks", "QuoteLayout.Citation", "QuoteLayout.Source",
            "SidebarLayout.Blocks", "SidebarLayout.Source", "SidebarLayout.Title",
            "StemLayout.Content", "StemLayout.Source", "StemLayout.StemType", "StemLayout.Title",
            "StemRun.Content", "StemRun.Source", "StemRun.StemType",
            "StrikethroughRun.Children", "StrikethroughRun.Source",
            "SubscriptRun.Children", "SubscriptRun.Source",
            "SuperscriptRun.Children", "SuperscriptRun.Source",
            "TableCellLayout.Alignment", "TableCellLayout.ColSpan", "TableCellLayout.Inlines", "TableCellLayout.IsHeader",
            "TableCellLayout.RowSpan", "TableCellLayout.Source",
            "TableLayout.HasFooter", "TableLayout.HasHeader", "TableLayout.Rows", "TableLayout.Source",
            "TableLayout.Title",
            "TableRowLayout.Cells", "TableRowLayout.Source",
            "TextRun.Source", "TextRun.Text",
            "ThematicBreakLayout.Source",
            "UnderlineRun.Children", "UnderlineRun.Source",
        ];

        var actual = typeof(BlockLayout).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "AdocNet.Layout" && t.IsClass && !t.IsAbstract && t != typeof(DocumentLayout))
            .SelectMany(t => t.GetProperties().Select(p => $"{t.Name}.{p.Name}"))
            .Order(StringComparer.Ordinal);

        Assert.Equal(compared.Order(StringComparer.Ordinal), actual);
    }
}
