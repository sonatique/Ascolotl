using System.Text.RegularExpressions;

namespace Ascolotl.Core.Editing;

/// <summary>A picture's own line in the source, changed: how wide it shows, and which file it is.</summary>
public static partial class PictureEditing
{
    /// <summary>
    /// The AsciiDoc <paramref name="block"/> with its picture <paramref name="width"/> pixels wide, or as wide as it is
    /// when null. Its height goes: it follows the width. Null when the block has no picture.
    /// </summary>
    public static string? WithWidth(string block, int? width)
    {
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

    /// <summary>The <paramref name="block"/> with another file as its picture, the rest as it was. Null when it has no picture.</summary>
    public static string? WithTarget(string block, string target, bool markdown) =>
        (markdown ? MarkdownImage() : Macro()).Match(block) is { Success: true } picture
            ? block.Remove(picture.Groups["target"].Index, picture.Groups["target"].Length).Insert(picture.Groups["target"].Index, target) : null;

    /// <summary>The file a picture's line names.</summary>
    public static string? Target(string block, bool markdown) =>
        (markdown ? MarkdownImage() : Macro()).Match(block) is { Success: true } picture ? picture.Groups["target"].Value : null;

    [GeneratedRegex(@"^image::(?<target>[^\s\[][^\[\r\n]*)\[(?<attributes>[^\r\n]*)\][ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex Macro();

    [GeneratedRegex(@"!\[(?:[^\]\\]|\\.)*\]\([ \t]*(?<target><[^>\r\n]*>|[^\s)]+)")]
    private static partial Regex MarkdownImage();

    // Between commas, but for those in quotes.
    [GeneratedRegex(@"(?<=^|,)(?:[^,""]|""[^""]*""|"")*(?=,|$)")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^\s*([\w-]+)\s*=")]
    private static partial Regex Name();
}
