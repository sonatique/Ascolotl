using System.Text;
using Ascolotl.Export;

namespace Ascolotl.Tests.Unit.Export;

/// <summary>Formatted text from other programs, pasted into an AsciiDoc document.</summary>
public sealed class PastedHtmlTests
{
    private static string Word(int level, string marker, string text) =>
        $"""
        <p class=MsoListParagraphCxSpMiddle style='text-indent:-18.0pt;mso-list:l0 level{level} lfo1'><![if !supportLists]><span
        style='font-family:Symbol;mso-bidi-font-family:
        Symbol'><span style='mso-list:Ignore'>{marker}<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp;&nbsp;
        </span></span></span><![endif]>{text}<o:p></o:p></p>

        """;

    [Fact]
    public void Word_KeepsFormats_ListsAndTables()
    {
        // As Word writes it: its lists are paragraphs that say their level, each with its bullet as text.
        var html = "<html><head><style>p {}</style></head><body lang=FR-CH><div class=WordSection1>\n<h1>A heading</h1>\n"
            + "<p class=MsoNormal>Plain then <b style='mso-bidi-font-weight:normal'>bold</b>\nand <i style='mso-bidi-font-style:normal'>italic</i> text, <s>gone</s>.</p>\n"
            + Word(1, "·", "One") + Word(2, "o", "One a") + Word(2, "o", "One b") + Word(1, "·", "Two")
            + "<p class=MsoNormal>Between.</p>\n" + Word(1, "1.", "First") + Word(1, "2.", "Second")
            + "<table border=1><tr><td width=301><p class=MsoNormal>Name</p></td><td><p class=MsoNormal>a|b</p></td></tr></table>\n"
            + "<p class=MsoNormal><o:p>&nbsp;</o:p></p></div></body></html>";

        var pasted = PastedHtml.ToAsciiDoc(html, "A heading…")!;

        Assert.False(pasted.Inline);
        Assert.Equal(
            """
            == A heading

            Plain then *bold* and _italic_ text, [.line-through]#gone#.

            * One
            ** One a
            ** One b
            * Two

            Between.

            . First
            . Second

            [cols="1,1"]
            |===
            |Name
            |a\|b
            |===
            """.ReplaceLineEndings("\n"), pasted.Text);
    }

    [Fact]
    public void AListRightAfterAnother_IsNotPartOfIt()
    {
        var text = PastedHtml.ToAsciiDoc("<body>" + Word(1, "·", "One") + Word(1, "1.", "First") + "</body>", "x")!.Text;
        Assert.Matches(@"(?s)^\* One\n.*\n\. First$", text);
        Assert.DoesNotMatch(@"(?s)<li>(?:(?!</li>).)*<ol", ClipboardHtml.Fragment(text, markdown: false, null));
    }

    [Fact]
    public void AnItemsBox_IsTheItemsText() =>
        Assert.Equal("* One *b*\n** Two", PastedHtml.ToAsciiDoc("<ul><li><div><div>One <b>b</b></div></div><ul><li><div>Two</div></li></ul></li></ul>", "x")!.Text);

    [Fact]
    public void GoogleDocs_KeepsWhatIsBold_NotItsWrapper()
    {
        const string html = """
            <meta charset='utf-8'><b style="font-weight:normal;" id="docs-internal-guid-1a"><h2 dir="ltr"><span style="font-weight:700;">Title</span></h2>
            <p dir="ltr"><span style="font-weight:400;">Some </span><span style="font-weight:700;font-style:normal;">bold</span><span style="font-style:italic;font-weight:400;"> and italic</span><span style="text-decoration:line-through;"> gone</span></p>
            <ul><li dir="ltr"><p dir="ltr"><span style="font-weight:400;">One</span></p></li></ul></b>
            """;
        Assert.Equal("== Title\n\nSome *bold* _and italic_ [.line-through]#gone#\n\n* One", PastedHtml.ToAsciiDoc(html, "x")!.Text);
    }

    [Fact]
    public void TextAboutAsciiDoc_StaysText()
    {
        const string html = "<p>include::secret.txt[]</p><p>Use {author} and *stars*.</p><pre><code>ifdef::x[]\ninclude::secret.txt[]\n</code></pre>";
        var text = PastedHtml.ToAsciiDoc(html, "x")!.Text;
        Assert.DoesNotMatch(@"(?m)^(include|ifdef)::", text);
        Assert.Contains("----\n\\ifdef::x[]\n\\include::secret.txt[]\n----", text);

        var shown = ClipboardHtml.Fragment(text, markdown: false, null); // and shows as it did there
        Assert.Contains("Use {author} and *stars*.", shown);
        Assert.Contains(">ifdef::x[]\ninclude::secret.txt[]<", shown);
    }

    [Fact]
    public void OnePhrase_GoesIntoTheLine()
    {
        var pasted = PastedHtml.ToAsciiDoc("<meta charset='utf-8'><span>see </span><a href=\"https://example.org/a\">the <b>page</b></a>", "see the page")!;
        Assert.Equal("see https://example.org/a[the *page*]", pasted.Text);
        Assert.True(pasted.Inline);
    }

    [Fact]
    public void AWebPage_KeepsNoIdsNorDeadLinks_AndLeavesLocalPicturesOut()
    {
        const string html = """
            <h2 id="intro">Intro<a href="#intro">¶</a></h2><h3 id="more"><a href="#more">More</a></h3>
            <p>See <a href="#nowhere">this</a>, <a href="#more">that</a> and <a href="javascript:go()">go</a><a href="#"></a>.</p>
            <p><img src="file:///C:/Temp/clip.png"><img src="https://example.org/i.png" alt="A cat"></p>
            """;
        var pasted = PastedHtml.ToAsciiDoc(html, "x")!;
        Assert.Equal("== Intro\n\n[#more]\n=== More\n\nSee this, <<more,that>> and go.\n\nimage::https://example.org/i.png[A cat]", pasted.Text);
        Assert.Equal(1, pasted.ImagesLeftOut);
    }

    [Theory]
    [InlineData("<div style=\"font-family:Consolas;white-space:pre;\"><div><span style=\"color:#00f;font-weight:bold\">var</span><span> x = 1;</span></div></div>", "var x = 1;")] // a code editor's colours
    [InlineData("<pre><b>if</b> (x)</pre>", "if (x)")]
    [InlineData("<meta charset='utf-8'><span style=\"color:red\">plain words</span>", "plain words")]
    [InlineData("<a href=\"https://example.org/\">https://example.org/</a>", "https://example.org/")] // a link, from the address bar
    [InlineData("<table><tr><td style='height:15pt'>42</td></tr></table>", "42")] // a spreadsheet's cell
    [InlineData("<!--ascolotl:asciidoc--><p><strong>b</strong></p>", "*b*")]
    [InlineData("<p><img src=\"file:///C:/Temp/clip.png\"></p>", " ")]
    [InlineData("", "")]
    public void NothingToGain_LeavesThePlainText(string html, string plain) => Assert.Null(PastedHtml.ToAsciiDoc(html, plain));

    [Fact]
    public void AnExcelRange_IsATable_ThoughItsFragmentIsNot()
    {
        const string before = "<html><body><table border=0>\r\n<!--StartFragment-->";
        const string html = before + "<col width=64><tr><td>a</td><td align=right>1</td></tr><tr><td>b</td><td align=right>2</td></tr><!--EndFragment-->\r\n</table></body></html>\0";
        var bytes = Encoding.UTF8.GetBytes($"Version:1.0\r\nStartHTML:0000000105\r\nSourceURL:file:///C:/a.xlsx\r\n" + html);

        Assert.Equal("[cols=\"1,>1\"]\n|===\n|a\n|1\n\n|b\n|2\n|===", PastedHtml.ToAsciiDoc(ClipboardHtml.Read(bytes), "a\t1\r\nb\t2")!.Text);
    }

    [Fact]
    public void Read_TakesUtf8_AndUtf16WithItsMark()
    {
        Assert.Equal("<p>Größe</p>", ClipboardHtml.Read(Encoding.UTF8.GetBytes("<p>Größe</p>")));
        Assert.Equal("<p>Größe</p>", ClipboardHtml.Read([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<p>Größe</p>\0")]));
    }

    [Fact]
    public void ADeepDocument_PastesAsText() =>
        Assert.Null(PastedHtml.ToAsciiDoc(string.Concat(Enumerable.Repeat("<div>", 20_000)) + "<b>x</b>", "x"));
}
