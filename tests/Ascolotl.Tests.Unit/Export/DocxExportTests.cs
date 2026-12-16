using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using AdocNet.Ast;
using Ascolotl.Core.Services;
using Ascolotl.Export;

namespace Ascolotl.Tests.Unit.Export;

public class DocxExportTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace CT = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [Fact]
    public void WritesAWordPackage_WithTheText()
    {
        var document = new DocumentNode { Title = "Report" };
        document.AddChild(new ParagraphNode { Text = "Hello Word." });

        using var stream = new MemoryStream();
        new DocxWriter().Write(document, stream, null);

        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("word/document.xml"));
        Assert.NotNull(zip.GetEntry("word/styles.xml"));
        Assert.NotNull(zip.GetEntry("word/numbering.xml"));

        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var xml = reader.ReadToEnd();
        Assert.Contains("Report", xml);
        Assert.Contains("Hello Word.", xml);
    }

    [Fact]
    public void ATitleAndSections_BecomeWordStyles()
    {
        var document = Document("= Report\n\n== Chapter\n\nThe text.\n");

        Assert.Equal("Report", StyleText(document, "Title"));
        Assert.Equal("Chapter", StyleText(document, "Heading1"));
    }

    /// <summary>A verse or a quote written as a paragraph is text, with its formats; only code is code.</summary>
    [Fact]
    public void AQuoteWrittenAsAParagraph_IsText()
    {
        var document = Document("[quote,Someone]\nSome *bold* words.\n");

        var paragraph = document.Descendants(W + "p").First(p => string.Concat(p.Descendants(W + "t").Select(t => t.Value)) == "Some bold words.");
        Assert.Contains(paragraph.Descendants(W + "r"), r => r.Element(W + "rPr")?.Element(W + "b") is not null && r.Value == "bold");
        Assert.DoesNotContain(paragraph.Descendants(W + "pStyle"), s => (string?)s.Attribute(W + "val") == "Code");

        var verse = Document("[verse]\n____\nRoses are *red*,\nviolets are blue.\n____\n");
        Assert.Single(verse.Descendants(W + "br")); // a verse keeps its lines
    }

    [Fact]
    public void Lists_UseWordNumbering()
    {
        var parts = Package("= Lists\n\n* one\n* two\n\n. first\n. second\n");
        var document = Xml(parts, "word/document.xml");

        var numbered = document.Descendants(W + "p")
            .Where(p => p.Element(W + "pPr")?.Element(W + "numPr") is not null)
            .ToList();
        Assert.Equal(4, numbered.Count);
        Assert.Equal(
            ["1", "1", "2", "2"],
            numbered.Select(p => (string?)p.Descendants(W + "numId").Single().Attribute(W + "val")).ToList());

        var numbering = Xml(parts, "word/numbering.xml");
        var formats = numbering.Descendants(W + "numFmt").Select(f => (string?)f.Attribute(W + "val")).ToList();
        Assert.Contains("bullet", formats);
        Assert.Contains("decimal", formats);
    }

    [Fact]
    public void OrderedLists_RestartAtOne_AndNestedItemsIndent()
    {
        var parts = Package("= Lists\n\n. a\n.. b\n. c\n\nBetween.\n\n. d\n");
        var document = Xml(parts, "word/document.xml");

        var items = document.Descendants(W + "numPr").ToDictionary(
            numbering => numbering.Parent!.Parent!.Value,
            numbering => (Id: (string)numbering.Element(W + "numId")!.Attribute(W + "val")!,
                Level: (string)numbering.Element(W + "ilvl")!.Attribute(W + "val")!));
        Assert.Equal(["0", "1", "0", "0"], new[] { "a", "b", "c", "d" }.Select(text => items[text].Level));
        Assert.Equal(items["a"].Id, items["c"].Id);
        Assert.NotEqual(items["a"].Id, items["d"].Id);

        var nums = Xml(parts, "word/numbering.xml").Descendants(W + "num")
            .ToDictionary(num => (string)num.Attribute(W + "numId")!);
        Assert.Equal(
            (string?)nums[items["a"].Id].Element(W + "abstractNumId")!.Attribute(W + "val"),
            (string?)nums[items["d"].Id].Element(W + "abstractNumId")!.Attribute(W + "val"));
        var restart = nums[items["d"].Id].Element(W + "lvlOverride")!;
        Assert.Equal("0", (string?)restart.Attribute(W + "ilvl"));
        Assert.Equal("1", (string?)restart.Element(W + "startOverride")!.Attribute(W + "val"));

        var started = Xml(Package("= List\n\n[start=4]\n. x\n"), "word/numbering.xml");
        Assert.Equal("4", (string?)started.Descendants(W + "startOverride").Single().Attribute(W + "val"));
    }

    [Fact]
    public void LinesOfOneParagraph_StayOneParagraph_WhileMarkedBreaksAndCodeKeepTheirs()
    {
        var document = Document("= Breaks\n\nOne sentence.\nAnother sentence.\n\nFirst line +\nSecond line\n\n----\nfirst();\nsecond();\n----\n");

        var paragraphs = document.Descendants(W + "body").Single().Elements(W + "p").Skip(1).ToList();
        Assert.Equal(3, paragraphs.Count);
        Assert.Equal("One sentence. Another sentence.", paragraphs[0].Value);
        Assert.Empty(paragraphs[0].Descendants(W + "br"));
        Assert.Single(paragraphs[1].Descendants(W + "br"));
        Assert.Single(paragraphs[2].Descendants(W + "br"));
    }

    [Fact]
    public void ADescriptionList_WritesItsTermsDescriptionsAndBlocks()
    {
        var document = Document("= Terms\n\nCPU:: The processor\nDisk:: The storage\n* SSD\n");

        var paragraphs = document.Descendants(W + "p").ToList();
        var term = Assert.Single(paragraphs, p => p.Value == "CPU");
        Assert.All(term.Elements(W + "r"), run => Assert.NotNull(run.Element(W + "rPr")?.Element(W + "b")));
        Assert.Contains(paragraphs, p => p.Value == "The processor");
        Assert.Contains(paragraphs, p => p.Value == "The storage");
        Assert.Contains(paragraphs, p => p.Value == "SSD" && p.Descendants(W + "numPr").Any());
    }

    [Fact]
    public void AnAsciiDocCell_WritesItsBlocks()
    {
        var document = Document("= Table\n\n|===\na|* one\n* two\n| plain\n|===\n");

        var cell = document.Descendants(W + "tc").First();
        Assert.DoesNotContain("*", cell.Value);
        Assert.Equal(
            ["one", "two"],
            cell.Elements(W + "p").Where(p => p.Descendants(W + "numPr").Any()).Select(p => p.Value).ToList());
    }

    [Fact]
    public void InlineMarkup_WritesTheTextItShows()
    {
        var text = Document("= Marks\n:experimental:\n\n"
            + "Press kbd:[Ctrl+S] in menu:File[Save], solve stem:[x^2], read this.footnote:disclaimer[The note.] "
            + "Again.footnote:disclaimer[] See the ((Cache, disk))(((Hidden))) and [[spot]]the #marked# H~2~O.\n").Root!.Value;

        Assert.Contains("Press Ctrl+S in File › Save, solve x^2, read this.[The note.] Again. See the Cache, disk and the marked H2O.", text);
        foreach (var hidden in new[] { "kbd", "menu", "latexmath", "asciimath", "disclaimer", "Hidden", "spot" })
            Assert.DoesNotContain(hidden, text);
    }

    [Fact]
    public void InlineMarkup_LooksInWordAsOnThePage()
    {
        var looks = Document("= Looks\n\nA [.line-through]#gone *now*# [.underline]#under# #mark# H~2~ x^3^ end\n").Descendants(W + "r")
            .Where(r => r.Element(W + "rPr") is not null)
            .Select(r => r.Value + ":" + string.Join(",", r.Element(W + "rPr")!.Elements().Select(e => e.Name.LocalName + (e.Attribute(W + "val")?.Value is { } v ? "=" + v : ""))));

        Assert.Equal(["gone :strike", "now:b,strike", "under:u=single", "mark:highlight=yellow", "2:vertAlign=subscript", "3:vertAlign=superscript"], looks);
    }

    [Fact]
    public void AControlCharacter_IsLeftOut_AndTheRestIsWritten()
    {
        var text = Document("= Codes\n\n----\nint a;\f\nint b; // 😀\n----\n").Root!.Value;

        Assert.Contains("int a;", text);
        Assert.Contains("int b; // 😀", text); // a character beyond the first plane stays whole
        Assert.DoesNotContain("\f", text);
    }

    [Fact]
    public void AStemBlock_WritesItsFormula()
    {
        var text = Document("= Formula\n\n[stem]\n++++\nsqrt(4) = 2\n++++\n").Root!.Value;

        Assert.Contains("sqrt(4) = 2", text);
    }

    [Fact]
    public void ATable_BecomesWordRowsAndCells()
    {
        var document = Document("= Table\n\n|===\n| Name | Age\n\n| Ann | 40\n|===\n");

        var table = Assert.Single(document.Descendants(W + "tbl"));
        var rows = table.Elements(W + "tr").ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, rows[0].Elements(W + "tc").Count());
        Assert.Contains("Ann", rows[1].Elements(W + "tc").SelectMany(cell => cell.Descendants(W + "t")).Select(t => t.Value));
        Assert.Contains("40", rows[1].Elements(W + "tc").SelectMany(cell => cell.Descendants(W + "t")).Select(t => t.Value));
    }

    [Theory]
    [InlineData("Cat", 9525)]
    [InlineData("Cat,width=300", 300 * 9525)]
    [InlineData("Cat,200px", 200 * 9525)]
    [InlineData("Cat,width=50%", 9525)]      // a part of the page: not known here
    [InlineData("Cat,width=90000", 6 * 914400)] // the page is no wider
    public void AnImage_IsAsWideAsItIsGiven(string attributes, long expected)
    {
        var folder = Directory.CreateTempSubdirectory("docx-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "pic.png"), OnePixelPng);
            var extent = Xml(Package($"image::pic.png[{attributes}]\n", folder), "word/document.xml").Descendants(WP + "extent").Single();
            Assert.Equal((expected, expected), ((long)extent.Attribute("cx")!, (long)extent.Attribute("cy")!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnImage_TravelsInThePackage_WithItsRelationship()
    {
        var folder = Directory.CreateTempSubdirectory("docx-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "pic.png"), OnePixelPng);

            var parts = Package("= Picture\n\nimage::pic.png[The picture]\n", folder);

            Assert.True(parts.ContainsKey("word/media/image1.png"));
            Assert.Equal(OnePixelPng, parts["word/media/image1.png"]);

            var document = Xml(parts, "word/document.xml");
            var inline = Assert.Single(document.Descendants(WP + "inline"));
            Assert.Equal("The picture", (string?)inline.Element(WP + "docPr")!.Attribute("descr"));

            Assert.True(uint.TryParse((string?)inline.Element(WP + "docPr")!.Attribute("id"), out _));

            var embed = (string?)inline.Descendants(A + "blip").Single().Attribute(R + "embed");
            Assert.NotNull(embed);
            var rels = Xml(parts, "word/_rels/document.xml.rels");
            Assert.Equal(P + "Relationships", rels.Root!.Name);
            var relationships = rels.Root!.Elements(P + "Relationship").ToList();
            Assert.Equal(3, relationships.Count);
            var relationship = Assert.Single(relationships, r => (string?)r.Attribute("Id") == embed);
            Assert.Equal("media/image1.png", (string?)relationship.Attribute("Target"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AMissingImage_BecomesItsText()
    {
        var parts = Package("= Picture\n\nimage::gone.png[The picture]\n");

        var document = Xml(parts, "word/document.xml");
        Assert.Contains("[Image: The picture]", document.Descendants(W + "t").Select(t => t.Value));
        Assert.DoesNotContain(parts.Keys, name => name.StartsWith("word/media/", StringComparison.Ordinal));
    }

    [Fact]
    public void StyleProperties_FollowTheOrderWordReads()
    {
        var styles = Xml(Package("= Report\n\nText.\n"), "word/styles.xml");

        foreach (var properties in styles.Descendants(W + "rPr"))
        {
            var names = properties.Elements().Select(e => e.Name.LocalName).ToList();
            var bold = names.IndexOf("b");
            var size = names.IndexOf("sz");
            if (bold >= 0 && size >= 0) Assert.True(bold < size, string.Join(",", names));
        }
    }

    [Fact]
    public void TextWithMarkupCharacters_IsEscapedOnce()
    {
        var text = "Fish & chips, 5 < 6 > 4, \"quoted\".";
        var node = new DocumentNode();
        node.AddChild(new ParagraphNode { Text = text });

        using var stream = new MemoryStream();
        new DocxWriter().Write(node, stream, null);
        stream.Position = 0;

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        var raw = reader.ReadToEnd();

        Assert.Contains("&amp;", raw);
        Assert.DoesNotContain("&amp;amp;", raw);
        var document = XDocument.Parse(raw);
        Assert.Equal(text, string.Concat(document.Descendants(W + "t").Select(t => t.Value)));
    }

    [Fact]
    public void EveryXmlPart_IsUtf8WithoutAByteOrderMark()
    {
        var parts = Package("= Report\n\nText.\n");

        foreach (var part in parts.Where(p => p.Key.EndsWith(".xml") || p.Key.EndsWith(".rels")))
        {
            Assert.False(part.Value.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), part.Key);
            Assert.Equal((byte)'<', part.Value[0]);
        }
    }

    [Fact]
    public void ThePackage_HoldsEveryPartItNames()
    {
        var folder = Directory.CreateTempSubdirectory("docx-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "pic.png"), OnePixelPng);
            var parts = Package("= Report\n\nText.\n\nimage::pic.png[Picture]\n", folder);

            foreach (var required in new[]
                     {
                         "[Content_Types].xml", "_rels/.rels", "word/document.xml",
                         "word/styles.xml", "word/numbering.xml", "word/_rels/document.xml.rels",
                     })
                Assert.True(parts.ContainsKey(required), required);

            foreach (var partName in Xml(parts, "[Content_Types].xml")
                         .Descendants(CT + "Override").Select(e => (string)e.Attribute("PartName")!))
                Assert.True(parts.ContainsKey(partName.TrimStart('/')), partName);
            foreach (var target in Xml(parts, "_rels/.rels")
                         .Root!.Elements(P + "Relationship").Select(r => (string)r.Attribute("Target")!))
                Assert.True(parts.ContainsKey(target), target);
            var media = (string?)Xml(parts, "[Content_Types].xml")
                .Descendants(CT + "Default")
                .Single(d => (string?)d.Attribute("Extension") == "png")
                .Attribute("ContentType");
            Assert.Equal("image/png", media);

            foreach (var xmlPart in parts.Where(part => part.Key.EndsWith(".xml") || part.Key.EndsWith(".rels")))
            {
                var parsed = XDocument.Parse(Encoding.UTF8.GetString(xmlPart.Value));
                Assert.NotNull(parsed.Root);
            }
            var document = Xml(parts, "word/document.xml");
            var body = document.Root!.Element(W + "body");
            Assert.NotNull(body);
            Assert.NotNull(body!.Element(W + "sectPr"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Dictionary<string, byte[]> Package(string source, string? folder = null)
    {
        var parsed = DocumentParser.Parse(source, false, folder);
        using var stream = new MemoryStream();
        new DocxWriter().Write(parsed.Document, stream, folder);
        stream.Position = 0;

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var content = entry.Open();
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            return copy.ToArray();
        });
    }

    private static XDocument Document(string source) => Xml(Package(source), "word/document.xml");

    private static XDocument Xml(Dictionary<string, byte[]> parts, string name) =>
        XDocument.Parse(Encoding.UTF8.GetString(parts[name]));

    private static string StyleText(XDocument document, string style) =>
        document.Descendants(W + "p")
            .Single(p => (string?)p.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val") == style)
            .Value;
}
