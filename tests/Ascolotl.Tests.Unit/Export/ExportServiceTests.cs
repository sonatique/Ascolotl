namespace Ascolotl.Tests.Unit.Export;

using AdocNet.Ast;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Export;

/// <summary>
/// Exercises <see cref="ExportService"/> end-to-end for every supported format,
/// rendering a real document and verifying the output file's basic signature.
/// </summary>
public class ExportServiceTests
{
    private const string Sample = """
        = Export Test

        Intro paragraph with *bold* and _italic_.

        == Section

        |===
        | Name | Value
        | A | 1
        |===
        """;

    private static async Task<(ExportResult result, byte[] bytes, string path)> ExportAsync(ExportFormat format)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ascolotl-export-{Guid.NewGuid():N}.{format.Extension()}");
        try
        {
            var result = await new ExportService().ExportAsync(Sample, false, null, path, format, ExportTheme.Asciidoctor, null, null, CancellationToken.None);
            var bytes = File.Exists(path) ? await File.ReadAllBytesAsync(path) : [];
            return (result, bytes, path);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // Device paths stand in for network ones here: a test must not reach out to a server.
    [Theory]
    [InlineData("image::/dev/zero[]")]
    [InlineData("|===\n| A | image:/dev/zero[] in a cell\n|===")]
    [InlineData("* item\n+\nNOTE: In a *bold image:/dev/zero[] run*.")]
    [InlineData(".An example\n====\nimage::/dev/zero[]\n====")]
    [InlineData("****\nAside image:/dev/zero[] here.\n****")]
    [InlineData("[source]\n----\nx // <1>\n----\n<1> See image:/dev/zero[].")]
    public async Task Export_ImageOnADevicePath_IsRefused(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ascolotl-export-{Guid.NewGuid():N}.pdf");

        var result = await new ExportService().ExportAsync($"= Doc\n\n{body}\n", false, Path.GetTempPath(), path,
            ExportFormat.Pdf, ExportTheme.Asciidoctor, null, null, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("/dev/zero", result.ErrorMessage);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(@"image::\\attacker\share\a.png[]", @"\\attacker\share\a.png")]
    [InlineData(":imagesdir: //attacker/share\n\nimage::a.png[]", "a.png")]
    [InlineData("image::img/a.png[] image:https://example.com/a.png[]", null)]
    [InlineData("image::data:image/png;base64,iVBORw0KGgo=[]", null)]
    public void FirstNetworkImage_FindsImagesOnOtherComputers(string body, string? expected)
    {
        if (body.Contains('\\') && !OperatingSystem.IsWindows())
            return; // \\server\share is a network path on Windows only
        var dir = Path.GetTempPath();
        var document = DocumentParser.Parse($"= Doc\n\n{body}\n", false, dir).Document;

        Assert.Equal(expected, ExportService.FirstNetworkImage(document, dir));
    }

    [Fact]
    public void FirstNetworkImage_ReadsFileUrlsAsPaths()
    {
        if (!OperatingSystem.IsWindows())
            return; // file://server/share is a network path on Windows only
        var dir = Path.GetTempPath();
        var document = DocumentParser.Parse("= Doc\n\nimage::file://attacker/share/a.png[]\n", false, dir).Document;

        Assert.Equal("file://attacker/share/a.png", ExportService.FirstNetworkImage(document, dir));
    }

    [Theory]
    [InlineData(ExportFormat.Pdf)]
    [InlineData(ExportFormat.PdfLandscape)]
    [InlineData(ExportFormat.Html)]
    [InlineData(ExportFormat.DocBook)]
    [InlineData(ExportFormat.Epub)]
    public async Task Export_ProducesNonEmptyFile(ExportFormat format)
    {
        var (result, bytes, _) = await ExportAsync(format);

        Assert.True(result.IsSuccess, $"{format} export failed: {result.ErrorMessage}");
        Assert.NotEmpty(bytes);
    }

    [Fact]
    public async Task Export_PdfLandscape_HasPdfSignatureAndPdfExtension()
    {
        Assert.Equal("pdf", ExportFormat.PdfLandscape.Extension());
        var (_, bytes, _) = await ExportAsync(ExportFormat.PdfLandscape);
        Assert.True(bytes.Length > 4 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P'
            && bytes[2] == (byte)'D' && bytes[3] == (byte)'F', "missing %PDF header");
    }

    /// <summary>Exports <paramref name="source"/> to PDF in a temp folder holding a small PNG.</summary>
    private static async Task<(ExportResult Result, string Text)> ExportPdfAsync(string source, PdfExportOptions? pdf, ExportFormat format = ExportFormat.Pdf)
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-pdfua-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "pic.png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            var path = Path.Combine(dir, "out.pdf");
            var result = await new ExportService().ExportAsync(source, false, dir, path, format, ExportTheme.Asciidoctor, null, pdf, CancellationToken.None);
            return (result, File.Exists(path) ? System.Text.Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path)) : "");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(ExportFormat.Pdf)]
    [InlineData(ExportFormat.PdfLandscape)]
    public async Task Export_AccessiblePdf_IsTaggedPdfUa_PlainPdfIsNot(ExportFormat format)
    {
        var (accessible, tagged) = await ExportPdfAsync(Sample, new PdfExportOptions(Accessible: true), format);
        var (plain, untagged) = await ExportPdfAsync(Sample, null, format);

        Assert.True(accessible.IsSuccess, accessible.ErrorMessage);
        Assert.Contains("pdfuaid:part", tagged);
        Assert.Contains("/MarkInfo", tagged);
        Assert.True(plain.IsSuccess, plain.ErrorMessage);
        Assert.DoesNotContain("pdfuaid:part", untagged);
    }

    [Fact]
    public async Task Export_AccessiblePdf_ReportsImagesWithoutAltText()
    {
        const string source = "= Pictures\n\nimage::pic.png[]\n\nimage::pic.png[A described picture]\n";

        var (accessible, _) = await ExportPdfAsync(source, new PdfExportOptions(Accessible: true));
        var (plain, _) = await ExportPdfAsync(source, null);

        Assert.True(accessible.IsSuccess, accessible.ErrorMessage);
        Assert.Single(accessible.Warnings);
        Assert.Empty(plain.Warnings);
    }

    /// <summary>The PDF and EPUB renderers draw none of these: each is replaced by what they do draw.</summary>
    [Theory]
    [InlineData("A #marked *bold* word# and [.line-through]#gone# end", "B(bold)|B(marked B(bold) word)|I(gone)")]
    [InlineData("== Title #marked#\n\nText", "B(marked)")]
    [InlineData("* item #a#\n\nterm #b#:: text #c#\n\n|===\n|cell #d#\n\na|* #e#\n|===\n\nNOTE: note #f#\n\nx.footnote:[note #g#]", "B(a)|B(b)|B(c)|B(d)|B(e)|B(f)|B(g)")]
    [InlineData("----\ncode <1>\n----\n<1> callout #h#", "B(h)")]
    [InlineData("The ((term)), *a #b#* and xref:other.adoc[Other] or xref:more.adoc[].", "B(a B(b))|B(b)|Other|more.adoc|term")]
    [InlineData("The ((knights, round table)) met.", "knights, round table")]
    public void KeepWords_LeavesNothingThePdfWouldDrop(string source, string expected)
    {
        var document = DocumentParser.Parse(source, false, null).Document;
        var words = Words(document);
        ExportService.KeepWords(document, ExportFormat.Pdf);
        var all = Inlines(document).ToList();
        Assert.DoesNotContain(all, i => i is HighlightInlineNode or IndexTermNode or InterDocumentXrefNode);
        Assert.Equal(words, Words(document));
        Assert.Equal(expected.Split('|'), all.Where(i => i is StrongInlineNode or EmphasisInlineNode || i is TextInlineNode { Value: "Other" or "more.adoc" or "term" or "knights, round table" })
            .Select(Shown).Distinct().Order(StringComparer.Ordinal));

        static string Words(AstNode node) => string.Concat(Inlines(node).Select(i => i switch
        {
            TextInlineNode t => t.Value, IndexTermNode t => string.Join(", ", t.Terms), InterDocumentXrefNode x => x.Label ?? x.Path, _ => "",
        }));
        static string Shown(AstNode node) => node switch
        {
            StrongInlineNode s => $"B({string.Concat(s.Children.Select(Shown))})",
            EmphasisInlineNode e => $"I({string.Concat(e.Children.Select(Shown))})",
            TextInlineNode t => t.Value,
            _ => "",
        };
    }

    /// <summary>A strike and an underline are tags, which show without a style sheet, in a paste too.</summary>
    [Theory]
    [InlineData("a [.line-through]#b *c*# d", false, "a <span class=\"line-through\"><s>b <strong>c</strong></s></span> d")]
    [InlineData("a [.underline.line-through]#b# #c#", false, "a <span class=\"underline line-through\"><s><u>b</u></s></span> <mark>c</mark>")]
    [InlineData("a [.red]#b#", false, "a <span class=\"red\">b</span>")]
    [InlineData("a ~~b **c**~~ d", true, "a <span class=\"line-through\"><s>b <strong>c</strong></s></span> d")]
    public void KeepWords_StrikesAndUnderlinesInHtml(string source, bool markdown, string expected) =>
        Assert.Contains($"<p>{expected}</p>", ClipboardHtml.Fragment(source, markdown, null));

    [Fact]
    public async Task Export_Epub_StrikesWordsAndKeepsIndexTerms()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ascolotl-export-{Guid.NewGuid():N}.epub");
        try
        {
            var result = await new ExportService().ExportAsync("= Book\n\nA [.line-through]#gone# #mark ((one))# ((term)) end.\n", false, null, path,
                ExportFormat.Epub, ExportTheme.Asciidoctor, null, null, CancellationToken.None);
            Assert.True(result.IsSuccess, result.ErrorMessage);
            using var book = System.IO.Compression.ZipFile.OpenRead(path);
            var pages = book.Entries.Where(e => e.Name.EndsWith(".xhtml", StringComparison.Ordinal))
                .Select(e => { using var page = new StreamReader(e.Open()); return page.ReadToEnd(); });
            Assert.Contains(pages, p => p.Contains("A <s>gone</s> <mark>mark one</mark> term end.", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Every inline node of <paramref name="node"/>, wherever its block keeps it.</summary>
    private static IEnumerable<AstNode> Inlines(AstNode node)
    {
        var lists = node.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0).Select(p => p.GetValue(node))
            .SelectMany(v => v switch
            {
                IEnumerable<AstNode> nodes => nodes,
                IEnumerable<CalloutEntry> entries => entries.SelectMany(e => e.Inlines),
                _ => [],
            }).Distinct(ReferenceEqualityComparer.Instance).Cast<AstNode>();
        return lists.SelectMany(n => Inlines(n).Prepend(n)).Where(n => n is InlineNode);
    }

    [Fact]
    public async Task Export_Pdf_HasPdfSignature()
    {
        var (_, bytes, _) = await ExportAsync(ExportFormat.Pdf);
        Assert.True(bytes.Length > 4 && bytes[0] == (byte)'%' && bytes[1] == (byte)'P'
            && bytes[2] == (byte)'D' && bytes[3] == (byte)'F', "missing %PDF header");
    }

    [Fact]
    public async Task Export_Epub_IsZipArchive()
    {
        var (_, bytes, _) = await ExportAsync(ExportFormat.Epub);
        Assert.True(bytes.Length > 2 && bytes[0] == 0x50 && bytes[1] == 0x4B, "missing PK (zip) header");
    }

    [Fact]
    public async Task Export_Html_IsStandaloneDocument()
    {
        var (_, bytes, _) = await ExportAsync(ExportFormat.Html);
        var html = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.Contains("<html", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Section", html);
    }

    [Fact]
    public async Task Export_DocBook_IsXml()
    {
        var (_, bytes, _) = await ExportAsync(ExportFormat.DocBook);
        var xml = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.StartsWith("<?xml", xml.TrimStart());
    }

    [Fact]
    public async Task Export_ImagesUnderImagesDir_AreReferredToThere_AndTheEpubCarriesThem()
    {
        var dir = Directory.CreateTempSubdirectory("ascolotl-images-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "img"));
            var png = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            File.WriteAllBytes(Path.Combine(dir, "img", "pic.png"), png);
            const string source = "= Book\n:imagesdir: img\n\nimage::pic.png[]\n";
            async Task<string> Export(ExportFormat format)
            {
                var path = Path.Combine(dir, "out." + format.Extension());
                var result = await new ExportService().ExportAsync(source, false, dir, path, format, ExportTheme.Asciidoctor, null, null, CancellationToken.None);
                Assert.True(result.IsSuccess, result.ErrorMessage);
                return path;
            }

            Assert.Contains("<img src=\"img/pic.png\" alt=\"pic\">", File.ReadAllText(await Export(ExportFormat.Html)));
            Assert.Contains("fileref=\"img/pic.png\"", File.ReadAllText(await Export(ExportFormat.DocBook)));
            using var epub = System.IO.Compression.ZipFile.OpenRead(await Export(ExportFormat.Epub));
            using var carried = new MemoryStream();
            epub.GetEntry("EPUB/img/pic.png")!.Open().CopyTo(carried);
            Assert.Equal(png, carried.ToArray());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
