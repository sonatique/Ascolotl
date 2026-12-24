using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Ascolotl.Core.Editing;

/// <summary>One page of an exported website.</summary>
/// <param name="RelativeHtmlPath">Output path relative to the site root, using '/'.</param>
/// <param name="Title">Human title (document title or file name).</param>
public readonly record struct SitePage(string RelativeHtmlPath, string Title);

/// <summary>
/// Pure helpers for exporting a project folder as a static HTML site: path
/// mapping, inter-document link rewriting, and the index
/// page. The I/O and AdocNet rendering live in the export service; everything
/// here is unit-testable.
/// </summary>
public static partial class WebsiteBuilder
{
    [GeneratedRegex("""(href\s*=\s*")([^"#:]+)\.(adoc|asciidoc|md|markdown)(#[^"]*)?(")""", RegexOptions.IgnoreCase)]
    private static partial Regex DocHrefRegex();

    /// <summary>Map a source-relative document path to its output path
    /// (same folders, .html extension, '/' separators).</summary>
    public static string ToHtmlPath(string relativeDocPath)
    {
        var normalized = relativeDocPath.Replace('\\', '/');
        var dot = normalized.LastIndexOf('.');
        return (dot < 0 ? normalized : normalized[..dot]) + ".html";
    }

    /// <summary>
    /// Rewrite links between exported documents: <c>href="…​.adoc"</c> (or
    /// .asciidoc, .md, .markdown), with or without a <c>#anchor</c>, becomes the .html
    /// equivalent. External URLs (scheme present) are left alone.
    /// </summary>
    public static string RewriteDocLinks(string html) =>
        DocHrefRegex().Replace(html, m =>
            m.Groups[1].Value + m.Groups[2].Value + ".html" + m.Groups[4].Value + m.Groups[5].Value);

    [GeneratedRegex("""\b(?:src|href|poster|data)\s*=\s*(?:"([^"]*)"|'([^']*)')""", RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceRegex();

    /// <summary>The files a page shows or links to, as paths from the page's folder: no web address,
    /// no path from a root, no anchor.</summary>
    public static IEnumerable<string> References(string html) =>
        ReferenceRegex().Matches(html)
            .Select(m => WebUtility.HtmlDecode(m.Groups[m.Groups[1].Success ? 1 : 2].Value).Split('#', '?')[0])
            .Where(target => target.Length > 0 && !target.Contains(':') && target[0] is not ('/' or '\\'))
            .Select(Uri.UnescapeDataString)
            .Where(target => !target.Contains('\0'));

    /// <summary>True when the project provides its own site index (an
    /// index.adoc or index.md at the root), in which case no index is generated.</summary>
    public static bool HasOwnIndex(IEnumerable<string> relativeDocPaths) =>
        relativeDocPaths.Any(p => p.IndexOfAny(['/', '\\']) < 0
            && Path.GetFileNameWithoutExtension(p).Equals("index", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Generate the site index: a minimal, dependency-free HTML page listing
    /// every exported page grouped by folder, in the order given.
    /// </summary>
    public static string BuildIndexHtml(string siteTitle, IReadOnlyList<SitePage> pages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.AppendLine($"<title>{Escape(siteTitle)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("body{font-family:-apple-system,'Segoe UI',sans-serif;max-width:640px;margin:3rem auto;padding:0 1rem;color:#2d2a26;background:#faf6f1}");
        sb.AppendLine("h1{font-size:1.5rem} h2{font-size:.8rem;text-transform:uppercase;letter-spacing:.06em;color:#7a7168;margin-top:1.6rem}");
        sb.AppendLine("ul{list-style:none;padding:0;margin:.3rem 0} li{margin:.25rem 0}");
        sb.AppendLine("a{color:#b03a5e;text-decoration:none} a:hover{text-decoration:underline}");
        sb.AppendLine("</style></head><body>");
        sb.AppendLine($"<h1>{Escape(siteTitle)}</h1>");

        string? currentFolder = null;
        var open = false;
        foreach (var page in pages)
        {
            var slash = page.RelativeHtmlPath.LastIndexOf('/');
            var folder = slash < 0 ? string.Empty : page.RelativeHtmlPath[..slash];
            if (folder != currentFolder)
            {
                if (open) sb.AppendLine("</ul>");
                if (folder.Length > 0)
                    sb.AppendLine($"<h2>{Escape(folder)}</h2>");
                sb.AppendLine("<ul>");
                open = true;
                currentFolder = folder;
            }
            else if (!open)
            {
                sb.AppendLine("<ul>");
                open = true;
            }
            // Per segment, so "My Notes/a#1.html" stays a path; the result needs no HTML escaping.
            var href = string.Join('/', page.RelativeHtmlPath.Split('/').Select(Uri.EscapeDataString));
            sb.AppendLine($"<li><a href=\"{href}\">{Escape(page.Title)}</a></li>");
        }
        if (open) sb.AppendLine("</ul>");

        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static string Escape(string s) => WebUtility.HtmlEncode(s);
}
