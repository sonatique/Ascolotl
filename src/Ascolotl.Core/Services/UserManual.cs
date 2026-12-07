using System.Globalization;
using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>
/// The user manual, docs/manual/manual.&lt;language&gt;.adoc, carried inside the app in each
/// interface language. Help > User Manual writes it to a file of its own and opens that in
/// Read, so it reads like any document.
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
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "Ascolotl", "manual", Strings.UserManualTitle + ".adoc");

    public static string Text => Read(Language);

    /// <summary>Writes the manual unless the file already holds this version of it.</summary>
    public static void Write()
    {
        var (path, text) = (FilePath, Text);
        if (File.Exists(path) && File.ReadAllText(path) == text)
            return; // an open manual tab sees no change on disk
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    internal static string Read(string language)
    {
        using var stream = typeof(UserManual).Assembly.GetManifestResourceStream($"manual.{language}.adoc")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
