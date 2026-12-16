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
    public void Width(string block, int? width, string? expected) => Assert.Equal(expected, PictureEditing.WithWidth(block, width));

    [Theory]
    [InlineData(false, ".A cat\nimage::cat.png[A cat,200]", ".A cat\nimage::dog.png[A cat,200]")]
    [InlineData(true, "![A cat](cat.png \"Tom\")", "![A cat](dog.png \"Tom\")")]
    [InlineData(true, "![A \\] cat](<my cat.png>)", "![A \\] cat](dog.png)")]
    [InlineData(true, "Some text.", null)]
    public void Target(bool markdown, string block, string? expected)
    {
        Assert.Equal(expected, PictureEditing.WithTarget(block, "dog.png", markdown));
        if (expected is not null) Assert.Equal("dog.png", PictureEditing.Target(expected, markdown));
    }
}
