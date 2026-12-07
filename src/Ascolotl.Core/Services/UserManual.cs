using System.Globalization;
using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>
/// The user manual, docs/manual/manual.&lt;language&gt;.adoc, carried inside the app in each
/// interface language. Help > User Manual writes it to a file of its own and opens that in
/// Read, so it reads like any document. It and the syntax examples are the app's own documents:
/// free to play with, their changes dropped on closing, never saved.
/// </summary>
public static class UserManual
{
    /// <summary>The interface's language if the manual has it, else English.</summary>
    public static string Language
    {
        get
        {
            var code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return UiLanguage.Codes.Contains(code) ? code : "en";
        }
    }

    /// <summary>
    /// Where the manual is written: the app's own per-user folder, as the diagram cache, so it never sits among
    /// the user's files (nor in a temporary folder that, on Linux, other users can write to).
    /// </summary>
    public static string FilePath => Path.Combine(Folder, Strings.UserManualTitle + ".adoc");

    internal static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "Ascolotl", "manual");

    /// <summary>The manual or a syntax example, by its very file: a copy saved beside it is the user's own.</summary>
    public static bool IsShipped(string? path) => path is not null
        && (FilePaths.Same(path, FilePath) || FilePaths.Same(path, SyntaxExamples.FilePath(false)) || FilePaths.Same(path, SyntaxExamples.FilePath(true)));

    public static string Text => Read(Language);

    public static void Write() => Write(FilePath, Text);

    /// <summary>Writes the document unless the file already holds this version of it.</summary>
    internal static void Write(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return; // an open tab sees no change on disk
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    internal static string Read(string language) => Resource($"manual.{language}.adoc");

    internal static string Resource(string name)
    {
        using var stream = typeof(UserManual).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
