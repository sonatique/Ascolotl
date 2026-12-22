using Ascolotl.Core.Resources;
namespace Ascolotl.Core.Models;

/// <summary>A format Import converts into a new AsciiDoc document.</summary>
public enum ImportFormat
{
    Word,
    Markdown,
    Html,
    Pdf,
    PlainText,
}

public static class ImportFormatExtensions
{
    public static string DisplayName(this ImportFormat format) => format switch
    {
        ImportFormat.Word => Strings.FormatWordDocument,
        ImportFormat.Markdown => "Markdown",
        ImportFormat.Html => "HTML",
        ImportFormat.Pdf => "PDF",
        ImportFormat.PlainText => Strings.FormatPlainText,
        _ => format.ToString(),
    };

    public static IReadOnlyList<string> Patterns(this ImportFormat format) => format switch
    {
        ImportFormat.Word => ["*.docx"],
        ImportFormat.Markdown => ["*.md", "*.markdown"],
        ImportFormat.Html => ["*.html", "*.htm"],
        ImportFormat.Pdf => ["*.pdf"],
        ImportFormat.PlainText => ["*.txt", "*.text"],
        _ => ["*.*"],
    };

    /// <summary>The format a file's extension names; null for one Import does not read.</summary>
    public static ImportFormat? Of(string path) => Path.GetExtension(path) is { Length: > 0 } extension
        ? Enum.GetValues<ImportFormat>().Cast<ImportFormat?>().FirstOrDefault(f => f!.Value.Patterns()
            .Any(p => string.Equals(p[1..], extension, StringComparison.OrdinalIgnoreCase)))
        : null;

    /// <summary>Whether opening the file converts it: Markdown and text open as they are.</summary>
    public static bool OpensConverted(string path) => Of(path) is ImportFormat.Word or ImportFormat.Pdf or ImportFormat.Html;
}
