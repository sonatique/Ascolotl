using AdocNet;
using AdocNet.Converters.Html;
using AdocNet.Parser;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Core.Resources;

namespace Ascolotl.Export;

/// <summary>
/// Renders a project folder to a static HTML site via AdocNet: one page per
/// document (folder structure mirrored), inter-document links rewritten to
/// .html, the files the pages refer to (images…) copied alongside, and a
/// generated index unless the project ships its own index.adoc.
/// </summary>
public sealed class WebsiteExportService : IWebsiteExportService
{
    public async Task<ExportResult> ExportAsync(
        string projectRoot,
        IReadOnlyList<string> relativeDocPaths,
        string outputFolder,
        CancellationToken cancellationToken)
    {
        try
        {
            // A link in a cloned repository can lead to any file of this computer: none becomes a page.
            relativeDocPaths = [.. relativeDocPaths.Where(rel => !ThroughLink(projectRoot, rel))];
            if (relativeDocPaths.Count == 0)
                return ExportResult.Failure(Strings.WebsiteNoDocuments);

            // a.adoc and a.asciidoc would both become a.html: refuse rather than
            // let one page silently replace the other.
            var clash = relativeDocPaths
                .GroupBy(WebsiteBuilder.ToHtmlPath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(g => g.Count() > 1);
            if (clash is not null)
                return ExportResult.Failure(
                    string.Format(Strings.WebsiteNameClash, string.Join(Strings.ListAnd, clash), clash.Key));

            var pages = new List<SitePage>();
            var referred = new HashSet<string>(StringComparer.FromComparison(FilePaths.Comparison));

            foreach (var rel in relativeDocPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var sourcePath = Path.Combine(projectRoot, rel);
                var source = (await TextFile.ReadAsync(sourcePath)).Text; // in its own encoding, as the editor opens it

                // Same parse settings as the preview and the other exports:
                // includes resolve against the document's folder and may leave it, within the project.
                var parsed = DocumentParser.Parse(source, MarkdownFile.Is(rel), Path.GetDirectoryName(sourcePath), projectFolder: projectRoot);
                if (ExportService.FirstNetworkImage(parsed.Document, Path.GetDirectoryName(sourcePath)) is { } image)
                    return ExportResult.Failure(string.Format(Strings.ExportNetworkImage, image));
                await ExportService.DrawDiagramsAsync(parsed.Document, embed: true, cancellationToken);

                var html = new HtmlRenderer().RenderToString(parsed.Document, new HtmlRenderOptions
                {
                    FullDocument = true,
                    EnableSyntaxHighlighting = true,
                    Theme = HtmlTheme.Asciidoctor,
                    StemRenderer = Formulas.Renderer,
                });
                html = WebsiteBuilder.RewriteDocLinks(html);
                referred.UnionWith(WebsiteBuilder.References(html)
                    .Select(target => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, target))));

                var relHtml = WebsiteBuilder.ToHtmlPath(rel);
                var outPath = Path.Combine(outputFolder, relHtml.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                await File.WriteAllTextAsync(outPath, html, cancellationToken);

                var title = string.IsNullOrWhiteSpace(parsed.Document.Title)
                    ? Path.GetFileNameWithoutExtension(rel)
                    : parsed.Document.Title;
                pages.Add(new SitePage(relHtml, title));
            }

            // A stale guide.html in the project never replaces the rendered page.
            var rendered = pages.Select(p => Path.GetFullPath(Path.Combine(projectRoot, p.RelativeHtmlPath))).ToHashSet(referred.Comparer);
            await Task.Run(() => CopyFiles(projectRoot, outputFolder, referred.Where(file => !rendered.Contains(file)), cancellationToken), cancellationToken);

            if (!WebsiteBuilder.HasOwnIndex(relativeDocPaths))
            {
                var siteTitle = Path.GetFileName(projectRoot.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrEmpty(siteTitle)) siteTitle = "Documentation";

                var index = WebsiteBuilder.BuildIndexHtml(siteTitle, pages);
                await File.WriteAllTextAsync(
                    Path.Combine(outputFolder, "index.html"), index, cancellationToken);
            }

            return ExportResult.Success();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ExportResult.Failure(string.Format(Strings.WebsiteExportFailedWithReason, ex.Message));
        }
    }

    /// <summary>
    /// Copies the files the pages refer to (images, downloads…) that are in the project: never one of
    /// its documents, of a dot-folder (.git…) or of an output folder inside it, and never through a link.
    /// Nothing when the output folder is the project's: the files are already beside the pages.
    /// </summary>
    // ponytail: a file only a page's own script or style sheet loads is not seen, and is to copy by hand.
    private static void CopyFiles(string projectRoot, string outputFolder, IEnumerable<string> files, CancellationToken cancellationToken)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot)) + Path.DirectorySeparatorChar;
        var output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputFolder)) + Path.DirectorySeparatorChar;
        if (output.Equals(root, FilePaths.Comparison)) return;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!file.StartsWith(root, FilePaths.Comparison) || !File.Exists(file)
                || output.StartsWith(root, FilePaths.Comparison) && file.StartsWith(output, FilePaths.Comparison))
                continue;
            var rel = file[root.Length..];
            if (rel.Split('/', '\\').Any(p => p.StartsWith('.'))
                || Path.GetExtension(rel).ToLowerInvariant() is ".adoc" or ".asciidoc"
                || MarkdownFile.Is(rel)
                || ThroughLink(root, rel))
                continue;

            var target = Path.Combine(outputFolder, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Whether the path, from the project down, is a link or goes through one.</summary>
    private static bool ThroughLink(string projectRoot, string relativePath)
    {
        var path = projectRoot;
        foreach (var part in relativePath.Split('/', '\\'))
            if (new FileInfo(path = Path.Combine(path, part)).LinkTarget is not null) return true;
        return false;
    }
}
