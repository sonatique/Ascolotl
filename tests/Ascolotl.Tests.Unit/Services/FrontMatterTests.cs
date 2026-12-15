using AdocNet.Ast;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

public class FrontMatterTests
{
    private const string Skill = "---\nname: demo\ndescription: A skill\n---\n\n# Title\n\nText\n";

    [Fact]
    public async Task Preview_ShowsTheFrontMatterOfAMarkdownFile_AsFirstBlock()
    {
        var result = await new AdocRenderService().RenderAsync(Skill, null, true, false, CancellationToken.None);

        var block = Assert.IsType<DelimitedBlockNode>(result.Document!.Children[0]);
        Assert.Equal("name: demo\ndescription: A skill", block.Content);
        Assert.Equal(1, block.Source.Start.Line);
        Assert.Equal(4, block.Source.End.Line);
    }

    [Theory]
    [InlineData("# Title\n\nText\n", true)]
    [InlineData("---\nname: demo\n---\n", false)]
    [InlineData("---\nname: demo\n", true)]
    public async Task Preview_ShowsNoBlock_WithoutFrontMatter_OrForAsciiDoc(string source, bool markdown)
    {
        var result = await new AdocRenderService().RenderAsync(source, null, markdown, false, CancellationToken.None);

        Assert.DoesNotContain(result.Document!.Children, n => n is DelimitedBlockNode { Language: "yaml" });
    }

    [Fact]
    public void Block_ReadsCrLfSources_AndEndsAtTheClosingFence()
    {
        var block = FrontMatter.Block("---\r\ntitle: x\r\n...\r\nBody\r\n");

        Assert.Equal("title: x", block!.Content);
        Assert.Equal(3, block.Source.End.Line);
        Assert.Equal(3, block.Source.End.Column);
    }
}
