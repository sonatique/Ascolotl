using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using AdocNet.Ast;

namespace Ascolotl.Export;

/// <summary>Writes a document as a Word .docx package: a zip of WordprocessingML parts, so it needs no Office library.</summary>
public sealed class DocxWriter
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace PIC = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace CT = "http://schemas.openxmlformats.org/package/2006/content-types";

    private sealed record ImagePart(string Id, string Name, byte[] Bytes, string Extension);

    public void Write(DocumentNode document, Stream output, string? imageBase)
    {
        var body = new XElement(W + "body");
        var images = new List<ImagePart>();
        var numbering = Numbering();

        if (document.Title is { Length: > 0 } title)
            body.Add(Paragraph([new(title)], "Title"));

        Blocks(body, document.Children, imageBase, images, numbering);

        body.Add(new XElement(W + "sectPr",
            new XElement(W + "pgSz", new XAttribute(W + "w", "11906"), new XAttribute(W + "h", "16838")),
            new XElement(W + "pgMar",
                new XAttribute(W + "top", "1440"), new XAttribute(W + "right", "1440"),
                new XAttribute(W + "bottom", "1440"), new XAttribute(W + "left", "1440"),
                new XAttribute(W + "header", "720"), new XAttribute(W + "footer", "720"),
                new XAttribute(W + "gutter", "0"))));

        var documentXml = new XDocument(
            new XElement(W + "document",
                new XAttribute(XNamespace.Xmlns + "w", W.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "wp", WP.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "pic", PIC.NamespaceName),
                body));

        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        Write(zip, "[Content_Types].xml", ContentTypes(images));
        Write(zip, "_rels/.rels", RootRelationships());
        Write(zip, "word/document.xml", documentXml);
        Write(zip, "word/styles.xml", Styles());
        Write(zip, "word/numbering.xml", new XDocument(numbering));
        Write(zip, "word/_rels/document.xml.rels", DocumentRelationships(images));
        foreach (var image in images)
            using (var entry = zip.CreateEntry("word/media/" + image.Name).Open())
                entry.Write(image.Bytes);
    }

    private static void Write(ZipArchive zip, string name, XDocument xml)
    {
        using var entry = zip.CreateEntry(name).Open();
        // UTF-8 without a byte-order mark, as the content types declare: Word reads it
        // either way, but a string parser does not take the marked form.
        using var writer = XmlWriter.Create(entry, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            Indent = false,
        });
        xml.Declaration = new XDeclaration("1.0", "utf-8", null);
        // A form feed in a listing, or another control character, has no place in XML: Word gets the rest.
        foreach (var text in xml.DescendantNodes().OfType<XText>()) text.Value = XmlSafe(text.Value);
        foreach (var attribute in xml.Descendants().Attributes()) attribute.Value = XmlSafe(attribute.Value);
        xml.Save(writer);
    }

    private static string XmlSafe(string text)
    {
        StringBuilder? kept = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], c))
            {
                kept?.Append(c).Append(text[i + 1]);
                i++;
            }
            else if (XmlConvert.IsXmlChar(c))
                kept?.Append(c);
            else
                kept ??= new StringBuilder(text, 0, i, text.Length);
        }
        return kept?.ToString() ?? text;
    }

    private static void Blocks(XElement parent, IEnumerable<AstNode> nodes, string? imageBase, List<ImagePart> images,
        XElement numbering, int depth = 0)
    {
        foreach (var node in nodes)
        {
            switch (node)
            {
                case SectionNode section:
                    // AsciiDoc level 1 (==) is Word's Heading 1; the title is Word's Title.
                    parent.Add(Paragraph(PlainRuns(section.TitleInlines, section.Title), "Heading" + Math.Clamp(section.Level, 1, 6)));
                    Blocks(parent, section.Children, imageBase, images, numbering, depth);
                    break;

                case ParagraphNode paragraph:
                    parent.Add(Paragraph(InlineRuns(paragraph.Inlines, paragraph.Text, paragraph.HasHardbreaks)));
                    break;

                case ListNode list:
                    var level = Math.Min(depth, 8);
                    var numId = 1; // every bullet list shares one
                    if (list.ListKind == ListKind.Ordered)
                    {
                        // Each numbered list is a list of its own in Word, so it counts from its start again
                        // (Word takes a start from 0 to 32767).
                        numId = numbering.Elements(W + "num").Count() + 1;
                        numbering.Add(new XElement(W + "num", new XAttribute(W + "numId", numId),
                            new XElement(W + "abstractNumId", new XAttribute(W + "val", "1")),
                            new XElement(W + "lvlOverride", new XAttribute(W + "ilvl", level),
                                new XElement(W + "startOverride", new XAttribute(W + "val", Math.Clamp(list.Start ?? 1, 0, 32767))))));
                    }
                    foreach (var item in list.Children.OfType<ListItemNode>())
                    {
                        parent.Add(Paragraph(InlineRuns(item.Inlines, item.Text), numbered: (numId, level)));
                        Blocks(parent, item.Children, imageBase, images, numbering, depth + 1);
                    }
                    break;

                case DescriptionListNode descriptions:
                    foreach (var item in descriptions.Children.OfType<DescriptionItemNode>())
                    {
                        foreach (var term in item.AllTermInlines ?? [item.TermInlines])
                            parent.Add(Paragraph(InlineRuns(term, "").Select(run => run with { Bold = true })));
                        if (InlineRuns(item.DescriptionInlines, item.Description) is { Count: > 0 } description)
                            parent.Add(Paragraph(description));
                        Blocks(parent, item.Children, imageBase, images, numbering, depth);
                    }
                    break;

                case StemBlockNode stem:
                    parent.Add(Code(stem.Content));
                    break;

                case DelimitedBlockNode block:
                    if (block.Inlines.Count > 0) // a verse, or a quote written as a paragraph
                        parent.Add(Paragraph(InlineRuns(block.Inlines, "", keepBreaks: block.BlockKind == DelimitedBlockKind.Verse)));
                    else if (block.Content is not null)
                        parent.Add(Code(block.Content));
                    else
                        Blocks(parent, block.Children, imageBase, images, numbering, depth);
                    if (block.Attribution is { Length: > 0 } attribution)
                        parent.Add(Paragraph([new("— " + attribution, Italic: true)]));
                    break;

                case AdmonitionNode admonition:
                    parent.Add(Paragraph([new(admonition.AdmonitionType.ToUpperInvariant() + (admonition.Text is null ? "" : ": "), Bold: true)],
                        style: "Heading2"));
                    if (admonition.Text is not null)
                        parent.Add(Paragraph(InlineRuns(admonition.Inlines, admonition.Text)));
                    else
                        Blocks(parent, admonition.Children, imageBase, images, numbering, depth);
                    break;

                case TableNode table:
                    parent.Add(Table(table, imageBase, images, numbering));
                    break;

                case BlockImageNode image:
                    AddImage(parent, image, imageBase, images);
                    if (image.Title is { Length: > 0 } caption)
                        parent.Add(Paragraph([new(caption, Italic: true)], "Caption"));
                    break;

                case PageBreakNode:
                    parent.Add(new XElement(W + "p", new XElement(W + "r", new XElement(W + "br", new XAttribute(W + "type", "page")))));
                    break;

                case ThematicBreakNode:
                    parent.Add(new XElement(W + "p",
                        new XElement(W + "pPr", new XElement(W + "pBdr", new XElement(W + "bottom",
                            new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "6"),
                            new XAttribute(W + "space", "1"), new XAttribute(W + "color", "auto"))))));
                    break;

                default:
                    if (node.Children.Count > 0) Blocks(parent, node.Children, imageBase, images, numbering, depth);
                    break;
            }
        }
    }

    private static XElement Paragraph(IEnumerable<Piece> runs,
        string? style = null, (int Id, int Level)? numbered = null)
    {
        var p = new XElement(W + "p");
        var properties = new XElement(W + "pPr");
        if (style is not null)
            properties.Add(new XElement(W + "pStyle", new XAttribute(W + "val", style)));
        if (numbered is (var numId, var level))
            properties.Add(new XElement(W + "numPr",
                new XElement(W + "ilvl", new XAttribute(W + "val", level)),
                new XElement(W + "numId", new XAttribute(W + "val", numId))));
        if (properties.HasElements) p.Add(properties);
        foreach (var run in runs) p.Add(Run(run));
        return p;
    }

    private static XElement Code(string text)
    {
        var p = new XElement(W + "p", new XElement(W + "pPr", new XElement(W + "pStyle", new XAttribute(W + "val", "Code"))));
        p.Add(Run(new(text.TrimEnd('\r', '\n'), Code: true)));
        return p;
    }

    /// <summary>Words of one look; <see cref="Raised"/> is Word's name for above or below the line.</summary>
    private readonly record struct Piece(string Text, bool Bold = false, bool Italic = false, bool Code = false,
        bool Strike = false, bool Underline = false, bool Mark = false, string? Raised = null);

    private static XElement Run(Piece piece)
    {
        var run = new XElement(W + "r");
        var properties = new XElement(W + "rPr");
        if (piece.Code) // the properties in the order Word reads them
        {
            properties.Add(new XElement(W + "rFonts",
                new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas")));
        }
        if (piece.Bold) properties.Add(new XElement(W + "b"));
        if (piece.Italic) properties.Add(new XElement(W + "i"));
        if (piece.Strike) properties.Add(new XElement(W + "strike"));
        if (piece.Mark) properties.Add(new XElement(W + "highlight", new XAttribute(W + "val", "yellow")));
        if (piece.Underline) properties.Add(new XElement(W + "u", new XAttribute(W + "val", "single")));
        if (piece.Raised is { } raised) properties.Add(new XElement(W + "vertAlign", new XAttribute(W + "val", raised)));
        if (properties.HasElements) run.Add(properties);
        var lines = piece.Text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) run.Add(new XElement(W + "br"));
            if (lines[i].Length > 0)
                run.Add(new XElement(W + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), lines[i]));
        }
        return run;
    }

    private static List<Piece> PlainRuns(IReadOnlyList<InlineNode> inlines, string fallback)
        => inlines.Count == 0 ? [new(fallback)] : InlineRuns(inlines, fallback);

    private static List<Piece> InlineRuns(IReadOnlyList<InlineNode> inlines, string fallback,
        bool keepBreaks = false)
    {
        var runs = new List<Piece>();
        if (inlines.Count == 0)
        {
            if (fallback.Length > 0) runs.Add(new(fallback));
            return runs;
        }
        foreach (var inline in inlines) Add(inline, default);
        return runs;

        void Add(InlineNode inline, Piece like)
        {
            switch (inline)
            {
                case StrongInlineNode strong:
                    foreach (var child in strong.Children) Add(child, like with { Bold = true });
                    break;
                case EmphasisInlineNode emphasis:
                    foreach (var child in emphasis.Children) Add(child, like with { Italic = true });
                    break;
                case MonospaceInlineNode monospace:
                    foreach (var child in monospace.Children) Add(child, like with { Code = true });
                    break;
                case HardBreakInlineNode hardBreak:
                    runs.Add(like with { Text = hardBreak.Value });
                    break;
                case TextInlineNode text:
                    // A line break in the source is a space, as in the preview and the PDF.
                    runs.Add(like with { Text = keepBreaks ? text.Value : text.Value.Replace('\n', ' ') });
                    break;
                case LinkInlineNode link:
                    runs.Add(like with { Text = link.Url });
                    break;
                case InlineLinkMacroNode link:
                    runs.Add(like with { Text = link.Label.Length > 0 ? link.Label : link.Url });
                    break;
                case CrossReferenceInlineNode xref:
                    runs.Add(like with { Text = xref.Label ?? xref.Target });
                    break;
                case InlineImageNode image:
                    runs.Add(like with { Text = ImageText(image.Alt, image.Target) });
                    break;
                case PassthroughInlineNode pass:
                    runs.Add(like with { Text = pass.Content });
                    break;
                case HighlightInlineNode highlight:
                    var strike = highlight.Roles?.Contains("line-through") == true;
                    var underline = highlight.Roles?.Contains("underline") == true;
                    foreach (var child in highlight.Children)
                        Add(child, like with { Strike = like.Strike || strike, Underline = like.Underline || underline, Mark = like.Mark || highlight.Roles is null or [] });
                    break;
                case InterDocumentXrefNode xref:
                    runs.Add(like with { Text = xref.Label ?? xref.Path });
                    break;
                case SubscriptInlineNode subscript:
                    runs.Add(like with { Text = subscript.Content, Raised = "subscript" });
                    break;
                case SuperscriptInlineNode superscript:
                    runs.Add(like with { Text = superscript.Content, Raised = "superscript" });
                    break;
                case StemInlineNode stem:
                    runs.Add(like with { Text = stem.Content, Code = true });
                    break;
                case IndexTermNode { Terms.Count: > 0 } term:
                    runs.Add(like with { Text = string.Join(", ", term.Terms) });
                    break;
                case FootnoteInlineNode { Inlines.Count: > 0 } footnote: // a footnote:id[] reference has no text
                    runs.Add(like with { Text = "[" });
                    foreach (var child in footnote.Inlines) Add(child, like);
                    runs.Add(like with { Text = "]" });
                    break;
                case InlineMacroNode { Name: "menu" } menu:
                    runs.Add(like with { Bold = true, Text = string.Join(" › ", [menu.Target, .. menu.Content.Split('>',
                        StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)]) });
                    break;
                case InlineMacroNode macro:
                    runs.Add(like with { Text = macro.Content, Code = like.Code || macro.Name == "kbd" });
                    break;
                default: // anchors and hidden index terms show nothing
                    foreach (var child in inline.Children.OfType<InlineNode>()) Add(child, like);
                    break;
            }
        }
    }

    private static XElement Table(TableNode table, string? imageBase, List<ImagePart> images, XElement numbering)
    {
        var rows = table.Children.OfType<TableRowNode>().ToList();
        var columns = rows.Count == 0 ? 1 : rows.Max(r => r.Children.OfType<TableCellNode>().Count());
        var element = new XElement(W + "tbl",
            new XElement(W + "tblPr",
                new XElement(W + "tblW", new XAttribute(W + "w", "0"), new XAttribute(W + "type", "auto")),
                new XElement(W + "tblBorders",
                    Border("top"), Border("left"), Border("bottom"), Border("right"), Border("insideH"), Border("insideV"))),
            new XElement(W + "tblGrid", Enumerable.Range(0, columns).Select(_ =>
                new XElement(W + "gridCol", new XAttribute(W + "w", (9000 / Math.Max(1, columns)).ToString(CultureInfo.InvariantCulture))))));

        for (var r = 0; r < rows.Count; r++)
        {
            var row = new XElement(W + "tr");
            var header = table.HasHeader && r == 0;
            foreach (var cell in rows[r].Children.OfType<TableCellNode>())
            {
                var properties = new XElement(W + "tcPr");
                if (cell.ColSpan > 1)
                    properties.Add(new XElement(W + "gridSpan", new XAttribute(W + "val", cell.ColSpan.ToString(CultureInfo.InvariantCulture))));
                var cellElement = new XElement(W + "tc");
                if (properties.HasElements) cellElement.Add(properties);
                if (cell.Children.Count > 0) // an a| cell holds blocks
                {
                    Blocks(cellElement, cell.Children, imageBase, images, numbering);
                    // Word wants every cell to end with a paragraph.
                    if (cellElement.LastNode is not XElement { Name.LocalName: "p" })
                        cellElement.Add(new XElement(W + "p"));
                }
                else
                {
                    cellElement.Add(Paragraph(InlineRuns(cell.Inlines, cell.Text).Select(run =>
                        run with { Bold = run.Bold || header })));
                }
                row.Add(cellElement);
            }
            element.Add(row);
        }
        return element;
    }

    private static XElement Border(string side) =>
        new(W + side, new XAttribute(W + "val", "single"), new XAttribute(W + "sz", "4"),
            new XAttribute(W + "space", "0"), new XAttribute(W + "color", "auto"));

    private static void AddImage(XElement parent, BlockImageNode image, string? imageBase, List<ImagePart> images)
    {
        var (target, alt) = (image.Target, image.Alt);
        var path = Resolve(target, imageBase);
        var extension = path is null ? null : Extension(path);
        if (extension is null || !TryRead(path!, out var bytes))
        {
            parent.Add(Paragraph([new(ImageText(alt, target), Italic: true)]));
            return;
        }

        var name = $"image{images.Count + 1}.{extension}";
        var id = $"rId{images.Count + 3}"; // rId1 styles, rId2 numbering
        images.Add(new ImagePart(id, name, bytes, extension));
        // The drawing id is a number, and the package's own: Word rejects a text one.
        parent.Add(new XElement(W + "p", new XElement(W + "r", Drawing(id, images.Count, name, bytes, image))));
    }

    /// <summary>The width a picture is given, a plain number of pixels; null for a part of the page and other units.</summary>
    private static int? Pixels(string? size) =>
        int.TryParse(size?.Trim() is { } s && s.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? s[..^2] : size, NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var pixels) && pixels > 0
            ? pixels : null;

    private static string ImageText(string alt, string target) => "[Image: " + (alt.Length > 0 ? alt : target) + "]";

    private static string? Extension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "png",
        ".jpg" or ".jpeg" => "jpeg",
        ".gif" => "gif",
        _ => null,
    };

    private static bool TryRead(string path, out byte[] bytes)
    {
        try
        {
            bytes = File.ReadAllBytes(path);
            return true;
        }
        catch (IOException)
        {
            bytes = [];
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            bytes = [];
            return false;
        }
    }

    private static XElement Drawing(string id, int number, string name, byte[] bytes, BlockImageNode image)
    {
        var alt = image.Alt;
        var (width, height) = Size(bytes);
        const long maxWidth = 6L * 914400; // six inches
        var cx = Math.Min(maxWidth, (Pixels(image.Width) ?? width) * 9525L); // 96 dpi
        var cy = (long)Math.Max(1, height) * cx / Math.Max(1, width);

        var blipFill = new XElement(PIC + "blipFill",
            new XElement(A + "blip", new XAttribute(R + "embed", id)),
            new XElement(A + "stretch", new XElement(A + "fillRect")));
        var spPr = new XElement(PIC + "spPr",
            new XElement(A + "xfrm",
                new XElement(A + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(A + "ext", new XAttribute("cx", cx), new XAttribute("cy", cy))),
            new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst")));
        var pic = new XElement(PIC + "pic",
            new XElement(PIC + "nvPicPr",
                new XElement(PIC + "cNvPr", new XAttribute("id", number), new XAttribute("name", name)),
                new XElement(PIC + "cNvPicPr")),
            blipFill, spPr);
        var graphic = new XElement(A + "graphic",
            new XElement(A + "graphicData",
                new XAttribute("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture"), pic));
        var inline = new XElement(WP + "inline",
            new XElement(WP + "extent", new XAttribute("cx", cx), new XAttribute("cy", cy)),
            new XElement(WP + "docPr", new XAttribute("id", number), new XAttribute("name", name),
                new XAttribute("descr", alt)),
            graphic);
        return new XElement(W + "drawing", inline);
    }

    private static string? Resolve(string target, string? baseDirectory)
    {
        if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
            || target.StartsWith("\\", StringComparison.Ordinal)
            || target.StartsWith("//", StringComparison.Ordinal))
            return null;
        try
        {
            var relative = target.Replace('/', Path.DirectorySeparatorChar);
            return baseDirectory is null ? Path.GetFullPath(relative) : Path.GetFullPath(Path.Combine(baseDirectory, relative));
        }
        catch
        {
            return null;
        }
    }

    private static (int Width, int Height) Size(byte[] bytes)
    {
        if (bytes.Length > 24 && bytes[0] == 0x89 && bytes[1] == 0x50)
            return (BigEndian(bytes, 16), BigEndian(bytes, 20));
        if (bytes.Length > 10 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
            return (bytes[6] | bytes[7] << 8, bytes[8] | bytes[9] << 8);
        if (bytes.Length > 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            for (var i = 2; i + 9 < bytes.Length;)
            {
                if (bytes[i] != 0xFF) { i++; continue; }
                var marker = bytes[i + 1];
                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3)
                    return ((bytes[i + 7] << 8) | bytes[i + 8], (bytes[i + 5] << 8) | bytes[i + 6]);
                if (marker is 0xD8 or 0xD9) { i += 2; continue; }
                var length = (bytes[i + 2] << 8) | bytes[i + 3];
                if (length <= 0) break;
                i += 2 + length;
            }
        }
        return (600, 400);
    }

    private static int BigEndian(byte[] bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];

    private static XDocument ContentTypes(List<ImagePart> images)
    {
        var types = new XElement(CT + "Types",
            new XElement(CT + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(CT + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(CT + "Default", new XAttribute("Extension", "png"), new XAttribute("ContentType", "image/png")),
            new XElement(CT + "Default", new XAttribute("Extension", "jpeg"), new XAttribute("ContentType", "image/jpeg")),
            new XElement(CT + "Default", new XAttribute("Extension", "gif"), new XAttribute("ContentType", "image/gif")),
            new XElement(CT + "Override", new XAttribute("PartName", "/word/document.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
            new XElement(CT + "Override", new XAttribute("PartName", "/word/styles.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml")),
            new XElement(CT + "Override", new XAttribute("PartName", "/word/numbering.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml")));
        return new XDocument(types);
    }

    private static XDocument RootRelationships() =>
        new(new XElement(P + "Relationships",
            new XElement(P + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                new XAttribute("Target", "word/document.xml"))));

    private static XDocument DocumentRelationships(List<ImagePart> images)
    {
        var relationships = new XElement(P + "Relationships",
            new XElement(P + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
                new XAttribute("Target", "styles.xml")),
            new XElement(P + "Relationship", new XAttribute("Id", "rId2"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering"),
                new XAttribute("Target", "numbering.xml")));
        foreach (var image in images)
            relationships.Add(new XElement(P + "Relationship", new XAttribute("Id", image.Id),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"),
                new XAttribute("Target", "media/" + image.Name)));
        return new XDocument(relationships);
    }

    private static XDocument Styles()
    {
        var styles = new XElement(W + "styles",
            new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "default", "1"),
                new XAttribute(W + "styleId", "Normal"), new XElement(W + "name", new XAttribute(W + "val", "Normal"))),
            Style("Title", "Title", 32, bold: true),
            Style("Heading1", "Heading 1", 24, bold: true),
            Style("Heading2", "Heading 2", 20, bold: true),
            Style("Heading3", "Heading 3", 16, bold: true),
            Style("Heading4", "Heading 4", 14, bold: true),
            Style("Heading5", "Heading 5", 12, bold: true),
            Style("Heading6", "Heading 6", 11, bold: true),
            new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", "Code"),
                new XElement(W + "name", new XAttribute(W + "val", "Code")),
                new XElement(W + "rPr", new XElement(W + "rFonts",
                    new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas")),
                    new XElement(W + "sz", new XAttribute(W + "val", "20")))),
            new XElement(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", "Caption"),
                new XElement(W + "name", new XAttribute(W + "val", "Caption")),
                new XElement(W + "rPr", new XElement(W + "i"))));
        return new XDocument(styles);

        static XElement Style(string id, string name, int size, bool bold) =>
            new(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id),
                new XElement(W + "name", new XAttribute(W + "val", name)),
                new XElement(W + "pPr", new XElement(W + "keepNext")),
                new XElement(W + "rPr",
                    // The schema reads the bold flag before the size.
                    bold ? new XElement(W + "b") : null,
                    new XElement(W + "sz", new XAttribute(W + "val", (size * 2).ToString(CultureInfo.InvariantCulture)))));
    }

    private static XElement Numbering()
    {
        var numbering = new XElement(W + "numbering");
        numbering.Add(AbstractNumbering(0, "bullet", "•", "Symbol"));
        numbering.Add(AbstractNumbering(1, "decimal", "%1.", null));
        numbering.Add(new XElement(W + "num", new XAttribute(W + "numId", "1"),
            new XElement(W + "abstractNumId", new XAttribute(W + "val", "0"))));
        return numbering;

        static XElement AbstractNumbering(int id, string format, string text, string? font)
        {
            var abstractNum = new XElement(W + "abstractNum", new XAttribute(W + "abstractNumId", id),
                new XElement(W + "multiLevelType", new XAttribute(W + "val", "hybridMultilevel")));
            for (var level = 0; level < 9; level++)
            {
                var lvl = new XElement(W + "lvl", new XAttribute(W + "ilvl", level),
                    new XElement(W + "start", new XAttribute(W + "val", "1")),
                    new XElement(W + "numFmt", new XAttribute(W + "val", format)),
                    new XElement(W + "lvlText", new XAttribute(W + "val", format == "bullet" ? text : $"%{level + 1}.")),
                    new XElement(W + "lvlJc", new XAttribute(W + "val", "left")),
                    new XElement(W + "pPr", new XElement(W + "ind",
                        new XAttribute(W + "left", (720 * (level + 1)).ToString(CultureInfo.InvariantCulture)),
                        new XAttribute(W + "hanging", "360"))));
                if (font is not null)
                    lvl.Add(new XElement(W + "rPr", new XElement(W + "rFonts",
                        new XAttribute(W + "ascii", font), new XAttribute(W + "hAnsi", font))));
                abstractNum.Add(lvl);
            }
            return abstractNum;
        }
    }
}
