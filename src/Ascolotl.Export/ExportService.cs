using AdocNet;
using AdocNet.Converters.DocBook;
using AdocNet.Converters.Epub;
using AdocNet.Converters.Html;
using AdocNet.Converters.Pdf;
using AdocNet.Ast;
using AdocNet.Layout;
using AdocNet.Layout.Builders;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.Resources;

namespace Ascolotl.Export;

/// <summary>
/// In-process document export backed by AdocNet's pure-managed converters
/// (PDF, HTML, DocBook, EPUB). No Chromium, no headless browser, no external
/// process. Parses the AsciiDoc source once and renders straight to the target
/// format's bytes on a worker thread.
/// </summary>
public sealed class ExportService : IExportService
{
    public Task<ExportResult> ExportAsync(
        string source, bool markdown, string? basePath, string outputPath, ExportFormat format,
        ExportTheme theme, string? stylePath, PdfExportOptions? pdf, CancellationToken cancellationToken,
        string? projectFolder = null)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // Includes may leave the document's folder (e.g. a shared
                // ../../copyright.adoc), within its project or repository.
                var parsed = DocumentParser.Parse(source, markdown, basePath, projectFolder: projectFolder);
                if (FirstNetworkImage(parsed.Document, basePath) is { } image)
                    return ExportResult.Failure(string.Format(Strings.ExportNetworkImage, image));
                // HTML and EPUB carry their diagrams inside; PDF reads the cached images, DocBook copies of them.
                var imagesBefore = ImageBlocks(parsed.Document, new(ReferenceEqualityComparer.Instance));
                DrawDiagramsAsync(parsed.Document, embed: format is ExportFormat.Html or ExportFormat.Epub, cancellationToken)
                    .GetAwaiter().GetResult(); // already on a worker thread

                // The style (the document's :pdf-theme:, else the user's choice)
                // drives PDF natively and HTML/EPUB through generated CSS.
                var docDir = basePath ?? Directory.GetCurrentDirectory();
                var attributes = parsed.Document.Attributes;
                var themePath = format is ExportFormat.DocBook or ExportFormat.Docx
                    ? null
                    : PdfThemeResolver.ResolveThemePath(attributes, docDir, stylePath);
                if (themePath is not null && !File.Exists(themePath))
                    return ExportResult.Failure(string.Format(Strings.ExportStyleNotFound, themePath));
                var styleCss = themePath is not null && format is ExportFormat.Html or ExportFormat.Epub
                    ? StyleCss.From(PdfThemeResolver.Load(themePath, attributes, docDir))
                    : null;

                var absolute = Path.GetFullPath(outputPath);
                var directory = Path.GetDirectoryName(absolute);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
                string? temp = null;
                try
                {
                    temp = absolute + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    List<string> warnings = [];
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024))
                    {
                        KeepWords(parsed.Document, format);
                        switch (format)
                        {
                            case ExportFormat.Pdf:
                            case ExportFormat.PdfLandscape:
                            {
                                // The style (asciidoctor-pdf theme) replaces the built-in look.
                                var page = themePath is not null
                                    ? PdfThemeResolver.Load(themePath, attributes, docDir)
                                    : ExportThemes.Pdf(theme);
                                // Landscape (~40% more width, for wide tables) swaps the
                                // page sides; the copy leaves the loaded options untouched.
                                var landscape = format == ExportFormat.PdfLandscape && page.PageWidth < page.PageHeight;
                                var options = new PdfRenderOptions(page)
                                {
                                    PageWidth = landscape ? page.PageHeight : page.PageWidth,
                                    PageHeight = landscape ? page.PageWidth : page.PageHeight,
                                    MetadataTitle = pdf?.Title,
                                    Accessibility = pdf?.Accessible == true,
                                    // AdocNet's PDF renderer loads images from here and
                                    // does not apply :imagesdir: itself.
                                    BaseDirectory = ImageBase(basePath, attributes.GetValueOrDefault("imagesdir", "")),
                                    StemRenderer = Formulas.Renderer,
                                };
                                var renderer = new PdfRenderer();
                                renderer.Render(parsed.Document, output, options);
                                warnings = [.. renderer.Warnings];
                                break;
                            }
                            case ExportFormat.Html:
                                new HtmlRenderer().Render(parsed.Document, output, new HtmlRenderOptions
                                {
                                    FullDocument = true,
                                    Theme = ExportThemes.Html(theme),
                                    BaseDirectory = basePath,
                                    CustomCss = styleCss,
                                    StemRenderer = Formulas.Renderer,
                                });
                                break;
                            case ExportFormat.DocBook:
                                CopyDiagramsBeside(parsed.Document, imagesBefore, absolute);
                                new DocBookRenderer().Render(parsed.Document, output, RenderOptions.Default);
                                break;
                            case ExportFormat.Epub:
                                new EpubRenderer().Render(parsed.Document, output, new EpubRenderOptions
                                {
                                    CustomCss = styleCss,
                                    StemRenderer = Formulas.Renderer,
                                    BaseDirectory = basePath, // the images found there go into the book
                                });
                                break;
                            case ExportFormat.Docx:
                                new DocxWriter().Write(parsed.Document, output, ImageBase(basePath, attributes.GetValueOrDefault("imagesdir", "")));
                                break;
                            default:
                                return ExportResult.Failure(string.Format(Strings.ExportUnsupportedFormat, format));
                        }
                    }

                    File.Move(temp, absolute, overwrite: true);
                    temp = null;
                    return ExportResult.Success(warnings);
                }
                finally
                {
                    if (temp is not null)
                    {
                        try { File.Delete(temp); } catch { /* best effort */ }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                // The target is read-only, permission-denied or held open by another
                // program. The existing message tells the user to close it and retry.
                return ExportResult.Failure(
                    string.Format(Strings.ExportFileInUse, Path.GetFileName(outputPath)));
            }
            catch (IOException ex) when (IsInUse(ex))
            {
                return ExportResult.Failure(
                    string.Format(Strings.ExportFileInUse, Path.GetFileName(outputPath)));
            }
            catch (Exception ex)
            {
                return ExportResult.Failure(string.Format(Strings.ExportFailedWithReason, format.DisplayName(), ex.Message));
            }
        }, cancellationToken);
    }

    /// <summary>
    /// The first image the document shows from a network or device path, or null.
    /// The converters open image paths as given, and on Windows opening \\server
    /// sends the user's sign-in there; an exported page would do the same when viewed.
    /// </summary>
    public static string? FirstNetworkImage(DocumentNode document, string? basePath)
    {
        var imagesDir = document.Attributes.GetValueOrDefault("imagesdir", "");
        return ImageTargets(new LayoutBuilder().Build(document).Children).FirstOrDefault(target =>
        {
            var path = target;
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
            {
                if (!uri.IsFile) return false; // a web or data: address is not opened as a path
                path = uri.LocalPath; // file://server/share is \\server\share
            }
            return LocalIncludeReader.IsBlocked(Path.Combine(basePath ?? "", imagesDir, path), basePath);
        });
    }

    // Every layout kind AdocNet 1.0.52 has (see LayoutEquality); the rest, formulas included, hold no images.
    private static IEnumerable<string> ImageTargets(IEnumerable<BlockLayout> blocks) => blocks.SelectMany(b => b switch
    {
        ImageLayout i => [i.Target],
        ParagraphLayout p => ImageTargets(p.Inlines),
        HeadingLayout h => ImageTargets(h.Inlines),
        AdmonitionLayout a => ImageTargets(a.Blocks),
        QuoteLayout q => ImageTargets(q.Blocks),
        ExampleLayout e => ImageTargets(e.Blocks),
        SidebarLayout s => ImageTargets(s.Blocks),
        CodeBlockLayout c => c.Callouts.SelectMany(callout => ImageTargets(callout.Inlines)),
        ListLayout l => ImageTargets(l.Items),
        ListItemLayout li => ImageTargets(li.Inlines).Concat(ImageTargets(li.Blocks)),
        DescriptionListLayout d => d.Items.SelectMany(i => ImageTargets(i.Term).Concat(ImageTargets(i.Description))),
        TableLayout t => t.Rows.SelectMany(r => r.Cells).SelectMany(c => ImageTargets(c.Inlines)),
        _ => [],
    });

    private static IEnumerable<string> ImageTargets(IEnumerable<InlineLayout> inlines) => inlines.SelectMany(i => i switch
    {
        ImageRun r => [r.Target],
        LinkRun x => ImageTargets(x.Children),
        BoldRun x => ImageTargets(x.Children),
        ItalicRun x => ImageTargets(x.Children),
        MonoRun x => ImageTargets(x.Children),
        SubscriptRun x => ImageTargets(x.Children),
        SuperscriptRun x => ImageTargets(x.Children),
        StrikethroughRun x => ImageTargets(x.Children),
        HighlightRun x => ImageTargets(x.Children),
        _ => [],
    });

    /// <summary>
    /// Turns the document's diagram blocks into images when the user chose a diagram renderer:
    /// draws the missing ones on a worker thread, then swaps them in.
    /// </summary>
    internal static async Task DrawDiagramsAsync(DocumentNode document, bool embed, CancellationToken cancellationToken)
    {
        if (Diagrams.Pass is not { } diagrams) return;
        await diagrams.GenerateAsync(document, cancellationToken).ConfigureAwait(false);
        diagrams.Apply(document, embed);
    }

    /// <summary>Readies the text of <paramref name="node"/> for the renderer of <paramref name="format"/>, so that no word and
    /// no strike or underline is lost. A PDF gets nodes it draws for those it leaves out: marked words (bold), struck
    /// ones (italic), links to other documents and index terms (text). HTML and EPUB get tags for a strike and an
    /// underline, which need no style sheet.</summary>
    // ponytail: for AdocNet 1.0.56, all but the tags in HTML, which a paste needs; the version after it draws them itself.
    public static void KeepWords(AstNode node, ExportFormat format)
    {
        if (format is ExportFormat.Docx or ExportFormat.DocBook) return;
        var pdf = format is ExportFormat.Pdf or ExportFormat.PdfLandscape;
        IReadOnlyList<IReadOnlyList<InlineNode>> texts = node switch
        {
            SectionNode n => [n.TitleInlines],
            ParagraphNode n => [n.Inlines],
            ListItemNode n => [n.Inlines],
            DescriptionItemNode n => [n.TermInlines, .. n.AllTermInlines ?? [], n.DescriptionInlines],
            AdmonitionNode n => [n.Inlines],
            TableCellNode n => [n.Inlines],
            DelimitedBlockNode n => [.. (n.Callouts ?? []).Select(c => c.Inlines)],
            BibliographyEntryNode n => [n.Inlines],
            StrongInlineNode n => [n.Children],
            EmphasisInlineNode n => [n.Children],
            MonospaceInlineNode n => [n.Children],
            HighlightInlineNode n => [n.Children],
            FootnoteInlineNode n => [n.Inlines],
            _ => [],
        };
        foreach (var list in texts.OfType<List<InlineNode>>().Distinct()) // a term may be there twice
            for (var i = 0; i < list.Count; i++)
            {
                IReadOnlyList<InlineNode>? shown = list[i] switch
                {
                    IndexTermNode { Terms.Count: > 0 } term when format != ExportFormat.Html => [new TextInlineNode { Value = term.Terms[0] }],
                    InterDocumentXrefNode link when pdf => [new TextInlineNode { Value = link.Label ?? link.Path }],
                    HighlightInlineNode { Roles: { } roles } struck when pdf && roles.Contains("line-through") => [new EmphasisInlineNode { Children = struck.Children }],
                    HighlightInlineNode marked when pdf => [new StrongInlineNode { Children = marked.Children }],
                    HighlightInlineNode { Roles.Count: > 0 } words when format == ExportFormat.Epub => Tagged(words), // all <mark> there
                    _ => null,
                };
                if (shown is not null)
                {
                    list.RemoveAt(i);
                    list.InsertRange(i, shown);
                }
                else if (list[i] is HighlightInlineNode { Children: List<InlineNode> words } look && Tagged(look) is var tagged && tagged.Count > words.Count)
                {
                    words.Clear();
                    words.AddRange(tagged);
                }
                if (i < list.Count) KeepWords(list[i], format);
            }
        foreach (var child in node.Children) KeepWords(child, format);

        static List<InlineNode> Tagged(HighlightInlineNode words)
        {
            List<InlineNode> all = [.. words.Children];
            foreach (var (role, tag) in new[] { ("underline", "u"), ("line-through", "s") })
                if (words.Roles?.Contains(role) == true)
                {
                    all.Insert(0, new PassthroughInlineNode { Content = $"<{tag}>" });
                    all.Add(new PassthroughInlineNode { Content = $"</{tag}>" });
                }
            return all;
        }
    }

    private static HashSet<BlockImageNode> ImageBlocks(AstNode node, HashSet<BlockImageNode> found)
    {
        if (node is BlockImageNode image) found.Add(image);
        foreach (var child in node.Children) ImageBlocks(child, found);
        return found;
    }

    /// <summary>The diagrams drawn into the cache, copied into a folder beside <paramref name="outputPath"/>
    /// and referred to there, so the file names no private path. True when one was.</summary>
    private static bool CopyDiagramsBeside(AstNode parent, HashSet<BlockImageNode> before, string outputPath)
    {
        var copied = false;
        for (var i = 0; i < parent.Children.Count; i++)
        {
            if (parent.Children[i] is not BlockImageNode image || before.Contains(image) || !Path.IsPathRooted(image.Target))
            {
                copied |= CopyDiagramsBeside(parent.Children[i], before, outputPath);
                continue;
            }
            var folder = Path.GetFileNameWithoutExtension(outputPath) + "-diagrams";
            var name = Path.GetFileName(image.Target);
            var copy = Path.Combine(Path.GetDirectoryName(outputPath)!, folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(image.Target, copy, overwrite: true);
            parent.RemoveChildAt(i);
            parent.InsertChild(i, new BlockImageNode
            {
                Target = folder + "/" + name,
                Alt = image.Alt,
                Title = image.Title,
                Id = image.Id,
                Reftext = image.Reftext,
                Roles = image.Roles,
                Source = image.Source,
            });
            copied = true;
        }
        if (copied) parent.InvalidateStructuralHash();
        return copied;
    }

    /// <summary>Windows sharing or lock violation: another program holds the file open.</summary>
    private static bool IsInUse(IOException ex) => (ex.HResult & 0xFFFF) is 5 or 32 or 33;

    /// <summary>Folder images load from; never a network or device path (:imagesdir: \server would leak credentials).
    /// An unsaved document has no folder: the diagram cache then, as the renderer loads no image without one.</summary>
    private static string? ImageBase(string? basePath, string imagesDir)
    {
        if (basePath is null) return Diagrams.CacheFolder;
        var dir = Path.Combine(basePath, imagesDir);
        return LocalIncludeReader.IsBlocked(dir, basePath) ? null : dir;
    }
}
