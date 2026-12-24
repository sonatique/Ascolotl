using System.Text.RegularExpressions;
using AdocNet.Ast;
using AdocNet.Importers;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Ascolotl.Export;

/// <summary>Formatted text from the clipboard (a web page, Word, Google Docs, a spreadsheet) as AsciiDoc.</summary>
public static partial class PastedHtml
{
    /// <param name="Text">The AsciiDoc.</param>
    /// <param name="Inline">It is one paragraph, and goes into a line of text; else whole blocks.</param>
    /// <param name="ImagesLeftOut">Pictures with no web address, which a document can't refer to.</param>
    public sealed record Result(string Text, bool Inline, int ImagesLeftOut);

    private const string ListEnd = "ascolotl-list-end";

    private const string Headings = "h1,h2,h3,h4,h5,h6";

    private const string Formats = Headings + ",b,strong,i,em,cite,s,del,strike,u,ins,mark,sub,sup,code,kbd,a[href],ul,ol,dl,blockquote,table,hr,img";

    /// <summary>The HTML as AsciiDoc, or null when its plain text does as well: no formats in it, code copied from an
    /// editor, AsciiDoc source copied from Ascolotl, or a lone web address.</summary>
    public static Result? ToAsciiDoc(string html, string? plain)
    {
        if (html.Contains(ClipboardHtml.SourceMark, StringComparison.Ordinal)
            || plain?.Trim() is { } address && !address.Any(char.IsWhiteSpace) && Uri.TryCreate(address, UriKind.Absolute, out _))
            return null;
        using var document = new HtmlParser().ParseDocument(html);
        if (document.Body is not { } body || body.QuerySelectorAll("*").Any(e => e.Ancestors().Skip(200).Any())) return null; // the importer recurses

        var imagesLeftOut = Clean(document, body);
        if (!body.QuerySelectorAll(Formats).Any(e => e.Closest("pre") is null) && body.QuerySelectorAll("p").Length < 2) return null;

        var result = new HtmlImporter(new ImportOptions { PromoteFirstHeadingToTitle = false }).ImportString(body.OuterHtml);
        var text = Directive().Replace(HeaderLines().Replace(result.AsciiDoc, ""), @"\").Replace(ListEnd, "//-").Trim();
        if (text.Length == 0) return null;
        return new Result(text, result.Document.Children is [ParagraphNode], imagesLeftOut);
    }

    /// <summary>What each program writes its own way, as the plain HTML the importer knows. Returns the number of pictures taken out.</summary>
    private static int Clean(IDocument document, IElement body)
    {
        // Word's own marks: the importer loses the text that follows one in a list item.
        foreach (var comment in body.Descendants<IComment>().ToList()) comment.Remove();
        foreach (var e in body.QuerySelectorAll("*").Where(e => e.LocalName.Contains(':')).ToList()) Unwrap(e);
        WordLists(document, body);
        foreach (var number in body.QuerySelectorAll("span[style]").Where(s => WordMarker().IsMatch(Style(s))).ToList()) number.Remove(); // a heading's

        // Google Docs puts all it copies in a <b> that isn't bold.
        foreach (var e in body.QuerySelectorAll("b,strong,i,em").Where(e => NotBold().IsMatch(Style(e)) || e.LocalName is "b" or "strong" && e.Closest(Headings) is not null).ToList())
            Unwrap(e);
        // Formats written as styles. Not in any span: a code editor colours and bolds the words of its copies too.
        foreach (var span in body.QuerySelectorAll("p span[style],li span[style],td span[style],th span[style],[id^=docs-internal-guid] span[style]"))
        {
            if (span.Closest(Headings) is not null) continue;
            if (Bold().IsMatch(Style(span)) && span.Closest("b,strong") is null) WrapContent(document, span, "b");
            if (Italic().IsMatch(Style(span)) && span.Closest("i,em") is null) WrapContent(document, span, "i");
            if (Strike().IsMatch(Style(span)) && span.Closest("s,del,strike") is null) WrapContent(document, span, "s");
        }

        // A web page gives its headings IDs, with a link to themselves; only those another link leads to are worth keeping.
        foreach (var a in body.QuerySelectorAll("a[href^='#']").Where(a => a.Closest(Headings) is not null).ToList())
            if (a.TextContent.Any(char.IsLetterOrDigit)) Unwrap(a); else a.Remove(); // else a ¶ or #, shown on hover
        foreach (var heading in body.QuerySelectorAll(Headings).Where(h => h.Id is { } id && !body.QuerySelectorAll("a[href]").Any(a => a.GetAttribute("href") == "#" + id)))
            heading.RemoveAttribute("id");

        // Links that lead nowhere from here: scripts, and places in the page that didn't come along.
        foreach (var a in body.QuerySelectorAll("a[href]").ToList())
            if (a.GetAttribute("href")!.Trim() is var href && (href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                || href == "#" || href.StartsWith('#') && document.GetElementById(href[1..]) is null))
                Unwrap(a);

        // An item's text in a box of its own is still the item's text.
        foreach (var box in body.QuerySelectorAll("li div:first-child").ToList())
            if (box.ParentElement is { LocalName: "li" }) Unwrap(box);

        // AsciiDoc takes a list right after another as a part of it, unless a comment stands between.
        foreach (var list in body.QuerySelectorAll("ul,ol,dl").ToList())
            if (list.NextElementSibling is { LocalName: "ul" or "ol" or "dl" } && list.Closest("li,dd,td,th") is null)
            {
                var end = document.CreateElement("p");
                end.TextContent = ListEnd;
                list.After(end);
            }

        // One cell of a spreadsheet is its text.
        foreach (var table in body.QuerySelectorAll("table").Where(t => t.QuerySelectorAll("td,th").Length == 1).ToList())
        {
            var text = document.CreateElement("p");
            text.Append([.. table.QuerySelector("td,th")!.ChildNodes]);
            table.Replace(text);
        }

        var local = body.QuerySelectorAll("img").Where(i => !WebAddress().IsMatch(i.GetAttribute("src") ?? "")).ToList();
        foreach (var image in local) image.Remove();
        return local.Count;
    }

    /// <summary>Word writes a list as paragraphs that name their level, each with its bullet or number as text.</summary>
    private static void WordLists(IDocument document, IElement body)
    {
        var open = new List<IElement>(); // the list at each level, the outermost first
        foreach (var p in body.QuerySelectorAll("p[style]").ToList())
        {
            if (WordLevel().Match(Style(p)) is not { Success: true } m) continue;
            var marker = p.QuerySelectorAll("span[style]").FirstOrDefault(s => WordMarker().IsMatch(Style(s)));
            var kind = marker is not null && Number().IsMatch(marker.TextContent) ? "ol" : "ul";
            marker?.Remove();

            var level = int.TryParse(m.Groups[1].Value, out var l) ? l : 1;
            if (open.Count == 0 || p.PreviousElementSibling != open[0] || level == 1 && open[0].LocalName != kind)
            {
                open = [document.CreateElement(kind)];
                p.Before(open[0]);
            }
            while (open.Count > level && open.Count > 1) open.RemoveAt(open.Count - 1);
            if (open.Count < level && open[^1].LastElementChild is { } parent)
            {
                open.Add(document.CreateElement(kind));
                parent.AppendChild(open[^1]);
            }
            var item = document.CreateElement("li");
            item.Append([.. p.ChildNodes]);
            open[^1].AppendChild(item);
            p.Remove();
        }
    }

    private static string Style(IElement e) => e.GetAttribute("style") ?? "";

    private static void Unwrap(IElement e) => e.Replace([.. e.ChildNodes]);

    private static void WrapContent(IDocument document, IElement e, string tag)
    {
        var wrapper = document.CreateElement(tag);
        wrapper.Append([.. e.ChildNodes]);
        e.AppendChild(wrapper);
    }

    // The header the importer gives a document (:sectnums: and the like): not for a part of one.
    [GeneratedRegex(@"\A(?::[\w-]+:.*\n)+")]
    private static partial Regex HeaderLines();

    // Text about AsciiDoc, even in a code block: it must not include a file or hide what follows here.
    [GeneratedRegex(@"^(?=(?:include|ifn?def|ifeval|endif)::)", RegexOptions.Multiline)]
    internal static partial Regex Directive();

    [GeneratedRegex(@"^https?://", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    [GeneratedRegex(@"mso-list:\s*l\d+\s+level(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex WordLevel();

    [GeneratedRegex(@"mso-list:\s*Ignore", RegexOptions.IgnoreCase)]
    private static partial Regex WordMarker();

    [GeneratedRegex(@"^\s*\(?\w+[.)]")]
    private static partial Regex Number();

    [GeneratedRegex(@"(?<![\w-])(?:font-weight:\s*(?:normal|[1-5]00)|font-style:\s*normal)", RegexOptions.IgnoreCase)]
    private static partial Regex NotBold();

    [GeneratedRegex(@"(?<![\w-])font-weight:\s*(?:bold|[6-9]00)", RegexOptions.IgnoreCase)]
    private static partial Regex Bold();

    [GeneratedRegex(@"(?<![\w-])font-style:\s*(?:italic|oblique)", RegexOptions.IgnoreCase)]
    private static partial Regex Italic();

    [GeneratedRegex(@"(?<![\w-])text-decoration(?:-line)?:[^;]*line-through", RegexOptions.IgnoreCase)]
    private static partial Regex Strike();
}
