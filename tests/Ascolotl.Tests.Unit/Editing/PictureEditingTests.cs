using Ascolotl.Core.Editing;

namespace Ascolotl.Tests.Unit.Editing;

public class PictureEditingTests
{
    [Theory]
    [InlineData("image::cat.png[]", 300, "image::cat.png[,width=300]")]
    [InlineData("image::cat.png[A cat]", 300, "image::cat.png[A cat,width=300]")]
    [InlineData("image::cat.png[A cat,200]", 300, "image::cat.png[A cat,300]")]
    [InlineData("image::cat.png[A cat,200,100]", 300, "image::cat.png[A cat,300]")]
    [InlineData("image::cat.png[A cat, width=200, height=100, link=big.png]", 300, "image::cat.png[A cat,width=300, link=big.png]")]
    [InlineData("image::cat.png[alt=A cat]", 300, "image::cat.png[alt=A cat,width=300]")]
    [InlineData("image::cat.png[\"A cat, asleep\",200]", 300, "image::cat.png[\"A cat, asleep\",300]")]
    [InlineData("image::cat.png[A 3\" cat]", 300, "image::cat.png[A 3\" cat,width=300]")]
    [InlineData(".A cat\r\nimage::cat.png[]\r\n", 300, ".A cat\r\nimage::cat.png[,width=300]\r\n")]
    [InlineData("image::cat.png[A cat,200,100]", null, "image::cat.png[A cat]")]
    [InlineData("image::cat.png[,width=200]", null, "image::cat.png[]")]
    [InlineData("image::cat.png[A cat,width=200,link=x]", null, "image::cat.png[A cat,link=x]")]
    [InlineData("Some text.", 300, null)]
    public void Width(string block, int? width, string? expected) => Assert.Equal(expected, PictureEditing.WithWidth(block, width, markdown: false));

    [Theory]
    [InlineData("image::cat.png[]", "center", "image::cat.png[,align=center]")]
    [InlineData("image::cat.png[A cat,300]", "right", "image::cat.png[A cat,300,align=right]")]
    [InlineData("image::cat.png[A cat, align=center, link=x]", "right", "image::cat.png[A cat, link=x,align=right]")]
    [InlineData("image::cat.png[A cat,align=center]", null, "image::cat.png[A cat]")]
    [InlineData("image::cat.png[,align=right]", null, "image::cat.png[]")]
    [InlineData("image::cat.png[A cat,float=right]", null, "image::cat.png[A cat]")]
    [InlineData(".A cat\r\nimage::cat.png[A cat]\r\n", "center", ".A cat\r\nimage::cat.png[A cat,align=center]\r\n")]
    [InlineData("Some text.", "center", null)]
    public void Alignment(string block, string? align, string? expected) => Assert.Equal(expected, PictureEditing.WithAlignment(block, align));

    /// <summary>In Markdown a size needs the tag; its other attributes stay.</summary>
    [Theory]
    [InlineData("![A cat](cat.png)", 300, "<img src=\"cat.png\" alt=\"A cat\" width=\"300\">")]
    [InlineData("![](cat.png)", 300, "<img src=\"cat.png\" alt=\"\" width=\"300\">")]
    [InlineData("![A \\] \"cat\" & <dog>](<my cat.png> \"Tom\")\r\n", 300, "<img src=\"my cat.png\" alt=\"A ] &quot;cat&quot; &amp; &lt;dog&gt;\" title=\"Tom\" width=\"300\">\r\n")]
    [InlineData("![Q&amp;A \\&amp;](x.png?a=1&amp;b=2&c=3)", 300, "<img src=\"x.png?a=1&amp;b=2&amp;c=3\" alt=\"Q&amp;A &amp;amp;\" width=\"300\">")]
    [InlineData("![A cat](cat.png)", null, "![A cat](cat.png)")]
    [InlineData("<img src=\"cat.png\" alt=\"the width=3 one\" width=\"200\" height='100' class=\"x\">", 300, "<img src=\"cat.png\" alt=\"the width=3 one\" class=\"x\" width=\"300\">")]
    [InlineData("<img alt='A > cat' width=200 src='cat.png'/>", 300, "<img alt='A > cat' src='cat.png' width=\"300\"/>")]
    [InlineData("<img src=\"cat.png\" alt=\"A cat\" width=\"200\">", null, "<img src=\"cat.png\" alt=\"A cat\">")]
    [InlineData("![A cat][ref]", 300, null)]
    public void WidthInMarkdown(string block, int? width, string? expected) => Assert.Equal(expected, PictureEditing.WithWidth(block, width, markdown: true));

    [Theory]
    [InlineData(false, ".A cat\nimage::cat.png[A cat,200]", ".A cat\nimage::dog.png[A cat,200]")]
    [InlineData(true, "![A cat](cat.png \"Tom\")", "![A cat](dog.png \"Tom\")")]
    [InlineData(true, "![A \\] cat](<my cat.png>)", "![A \\] cat](dog.png)")]
    [InlineData(true, "<img data-src=\"x\" src=\"cat.png\" width=\"30\">", "<img data-src=\"x\" src=\"dog.png\" width=\"30\">")]
    [InlineData(true, "Some text.", null)]
    public void Target(bool markdown, string block, string? expected)
    {
        Assert.Equal(expected, PictureEditing.WithTarget(block, "dog.png", markdown));
        if (expected is not null) Assert.Equal("dog.png", PictureEditing.Target(expected, markdown));
    }
}
