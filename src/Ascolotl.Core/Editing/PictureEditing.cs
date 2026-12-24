using System.Net;
using System.Text.RegularExpressions;

namespace Ascolotl.Core.Editing;

/// <summary>A picture's own line in the source, changed: how wide it shows, and which file it is.</summary>
public static partial class PictureEditing
{
    /// <summary>
    /// The <paramref name="block"/> with its picture <paramref name="width"/> pixels wide, or as wide as it is
    /// when null. Its height goes: it follows the width. Null when the block has no picture.
    /// </summary>
    public static string? WithWidth(string block, int? width, bool markdown)
    {
        if (markdown) return WithWidthInMarkdown(block, width);
        if (Macro().Match(block) is not { Success: true } macro) return null;
        var attributes = macro.Groups["attributes"];
        var kept = new List<string>();
        var (place, written) = (0, false);
        foreach (Match part in Attribute().Matches(attributes.Value))
        {
            var name = Name().Match(part.Value) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;
            // Without names, the second is the width and the third the height.
            var isWidth = name is "width" || name is null && place == 1;
            var isHeight = name is "height" || name is null && place == 2;
            if (name is null) place++;
            if (isHeight) continue;
            if (!isWidth) kept.Add(part.Value);
            else if (width is not null && !written)
            {
                kept.Add(name is null ? $"{width}" : $"width={width}");
                written = true;
            }
        }
        if (width is not null && !written)
        {
            if (kept.Count == 0) kept.Add(""); // the description is the first, even when there is none
            kept.Add($"width={width}");
        }
        return block.Remove(attributes.Index, attributes.Length).Insert(attributes.Index, string.Join(',', kept));
    }

    /// <summary>
    /// The <paramref name="block"/> with its picture to the <c>center</c> or the <c>right</c> of the page, or to the left when
    /// <paramref name="align"/> is null. A <c>float</c> goes too: it would keep the picture to its side. Null when the block has no picture.
    /// </summary>
    public static string? WithAlignment(string block, string? align)
    {
        if (Macro().Match(block) is not { Success: true } macro) return null;
        var attributes = macro.Groups["attributes"];
        var kept = Attribute().Matches(attributes.Value).Select(part => part.Value)
            .Where(part => Name().Match(part) is not { Success: true } name || name.Groups[1].Value.ToLowerInvariant() is not ("align" or "float")).ToList();
        if (align is not null)
        {
            if (kept.Count == 0) kept.Add(""); // the description is the first, even when there is none
            kept.Add($"align={align}");
        }
        return block.Remove(attributes.Index, attributes.Length).Insert(attributes.Index, string.Join(',', kept));
    }

    // Markdown has no width but in HTML's own tag.
    private static string? WithWidthInMarkdown(string block, int? width)
    {
        if (MarkdownImage().Match(block) is not { Success: true } picture) return null;
        var tag = picture.Value;
        if (tag[0] == '!')
        {
            if (width is null) return block;
            var title = picture.Groups["title"] is { Success: true, Length: > 2 } t ? $" title=\"{Attribute(t.Value[1..^1])}\"" : "";
            tag = $"<img src=\"{Attribute(picture.Groups["target"].Value.Trim('<', '>'))}\" alt=\"{Attribute(picture.Groups["alt"].Value)}\"{title}>";
        }
        tag = TagSize().Replace(tag, m => m.Groups["size"].Success ? "" : m.Value);
        if (width is not null) tag = tag.Insert(tag.Length - (tag.EndsWith("/>", StringComparison.Ordinal) ? 2 : 1), $" width=\"{width}\"");
        return block.Remove(picture.Index, picture.Length).Insert(picture.Index, tag);

        // Markdown takes &amp; as HTML does, and \&amp; as written.
        static string Attribute(string words) =>
            WebUtility.HtmlEncode(WebUtility.HtmlDecode(Escaped().Replace(words, m => WebUtility.HtmlEncode(m.Groups[1].Value))));
    }

    /// <summary>The <paramref name="block"/> with another file as its picture, the rest as it was. Null when it has no picture.</summary>
    public static string? WithTarget(string block, string target, bool markdown) =>
        (markdown ? MarkdownImage() : Macro()).Match(block) is { Success: true } picture
            ? block.Remove(picture.Groups["target"].Index, picture.Groups["target"].Length)
                .Insert(picture.Groups["target"].Index, picture.Value[0] == '<' ? WebUtility.HtmlEncode(target.Trim('<', '>')) : target) : null;

    /// <summary>The file a picture's line names.</summary>
    public static string? Target(string block, bool markdown) =>
        (markdown ? MarkdownImage() : Macro()).Match(block) is { Success: true } picture ? picture.Groups["target"].Value : null;

    [GeneratedRegex(@"^image::(?<target>[^\s\[][^\[\r\n]*)\[(?<attributes>[^\r\n]*)\][ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex Macro();

    [GeneratedRegex(@"!\[(?<alt>(?:[^\]\\]|\\.)*)\]\([ \t]*(?<target><[^>\r\n]*>|[^\s)]+)(?:\s+(?<title>""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'))?\s*\)"
        + @"|<img\s(?:[^<>""']|""[^""]*""|'[^']*')*?(?<=\s)src\s*=\s*(?:""(?<target>[^""]*)""|'(?<target>[^']*)')(?:[^<>""']|""[^""]*""|'[^']*')*>", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownImage();

    // A value is stepped over whole: what is in it is no size.
    [GeneratedRegex(@"(?<size>\s+(?:width|height)\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'>/]+))|""[^""]*""|'[^']*'", RegexOptions.IgnoreCase)]
    private static partial Regex TagSize();

    /// <summary>A mark Markdown takes as it is.</summary>
    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])")]
    private static partial Regex Escaped();

    // Between commas, but for those in quotes.
    [GeneratedRegex(@"(?<=^|,)(?:[^,""]|""[^""]*""|"")*(?=,|$)")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^\s*([\w-]+)\s*=")]
    private static partial Regex Name();
}
