using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>
/// For each format, a document that shows its common constructs, docs/examples/syntax-examples.adoc and .md,
/// carried inside the app like the manual. Help opens it in Split: the source beside the page it makes.
/// </summary>
public static class SyntaxExamples
{
    public static string FilePath(bool markdown) => Path.Combine(UserManual.Folder,
        markdown ? Strings.MarkdownSyntaxExamplesTitle + ".md" : Strings.AsciiDocSyntaxExamplesTitle + ".adoc");

    public static string Text(bool markdown) => UserManual.Resource(markdown ? "syntax-examples.md" : "syntax-examples.adoc");

    /// <summary>The picture both show, beside them.</summary>
    internal const string Image = "syntax-examples.png";

    /// <summary>Writes the examples, unless the file already holds this version, and their picture.</summary>
    public static void Write(bool markdown)
    {
        UserManual.Write(FilePath(markdown), Text(markdown));
        using var picture = typeof(SyntaxExamples).Assembly.GetManifestResourceStream(Image)!;
        var path = Path.Combine(UserManual.Folder, Image);
        if (File.Exists(path) && new FileInfo(path).Length == picture.Length) return; // as shipped
        using var file = File.Create(path);
        picture.CopyTo(file);
    }
}
