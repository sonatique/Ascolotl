using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Ascolotl.Core.Editing.Assist;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;

namespace Ascolotl.App.Services;

/// <summary>An image pasted, dropped or picked into a document: saved beside it, and referred to from it.</summary>
internal static partial class PastedImage
{
    /// <summary>The clipboard holds an image and no text: with text, the text is what's pasted.</summary>
    public static async Task<bool> OnlyImageAsync(IClipboard clipboard)
    {
        var formats = await clipboard.GetDataFormatsAsync();
        return formats.Contains(DataFormat.Bitmap) && !formats.Contains(DataFormat.Text);
    }

    /// <summary>
    /// Saves the clipboard's image in the document's <c>:imagesdir:</c>, or else in <c>images/</c>,
    /// both inside <paramref name="documentFolder"/>, under a new name. Returns the image as the
    /// document refers to it, or null when it wasn't saved (the reason given to <paramref name="status"/>).
    /// </summary>
    public static async Task<string?> SaveAsync(IClipboard clipboard, string documentFolder, string documentText,
        bool markdown, Action<string> status)
    {
        if (Place(documentFolder, documentText, markdown) is not var (folder, prefix))
        {
            status(Strings.StatusImagesDirOutside);
            return null;
        }
        using var bitmap = await clipboard.TryGetBitmapAsync();
        if (bitmap is null) return null;
        try
        {
            Directory.CreateDirectory(folder);
            var file = FreeName(folder, $"pasted-{DateTime.Now:yyyyMMdd-HHmmss}", ".png");
            bitmap.Save(Path.Combine(folder, file));
            return prefix + file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status(string.Format(Strings.StatusImagePasteFailed, ex.Message));
            return null;
        }
    }

    public static bool IsImage(string path) =>
        MarkdownAssist.ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>The image files the user picks; none when cancelled.</summary>
    public static async Task<IReadOnlyList<string>> PickAsync(TopLevel window, bool several = true)
    {
        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.InsertImageFile.TrimEnd('…', ' ', '\u00A0'),
            AllowMultiple = several,
            FileTypeFilter = [new FilePickerFileType(Strings.FormatImage)
            {
                Patterns = [.. MarkdownAssist.ImageExtensions.Select(extension => "*" + extension)],
                AppleUniformTypeIdentifiers = ["public.image"],
                MimeTypes = ["image/*"],
            }],
        });
        return [.. files.Select(file => file.TryGetLocalPath()).OfType<string>()];
    }

    /// <summary>
    /// What shows the image <paramref name="files"/> in the document: blocks of their own, or words in a line.
    /// A file the document can already name stays where it is; another is copied to where a pasted image goes.
    /// Null when there is none to show (the reason given to <paramref name="status"/>).
    /// </summary>
    public static async Task<string?> ReferencesAsync(IReadOnlyList<string> files, string? documentFolder, string documentText,
        bool markdown, bool ownLine, Action<string> status)
    {
        if (files.Count == 0) return null;
        if (documentFolder is not { Length: > 0 })
        {
            status(Strings.StatusSaveBeforePastingImage);
            return null;
        }
        if (Place(documentFolder, documentText, markdown) is not var (folder, prefix))
        {
            status(Strings.StatusImagesDirOutside);
            return null;
        }
        var root = prefix.Length == 0 ? folder : documentFolder;
        var references = new List<string>();
        try
        {
            foreach (var path in files)
            {
                var target = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                // Rooted: on another drive, or a network share.
                if (Path.IsPathRooted(target) || target.StartsWith("../", StringComparison.Ordinal) || Unplain().IsMatch(target.Replace("/", "")))
                {
                    Directory.CreateDirectory(folder);
                    var file = FreeName(folder, Unplain().Replace(Path.GetFileNameWithoutExtension(path), "-"), Path.GetExtension(path));
                    await Task.Run(() => File.Copy(path, Path.Combine(folder, file)));
                    target = prefix + file;
                    status(string.Format(Strings.StatusImagePasted, target));
                }
                references.Add(Reference(target, markdown, ownLine));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status(string.Format(Strings.StatusImagePasteFailed, ex.Message)); // those before it still go in
        }
        return references.Count == 0 ? null : string.Join(ownLine ? "\n\n" : " ", references);
    }

    private static string FreeName(string folder, string name, string extension)
    {
        var file = name + extension;
        for (var n = 2; File.Exists(Path.Combine(folder, file)); n++) file = $"{name}-{n}{extension}";
        return file;
    }

    /// <summary>What a name in a macro or a Markdown link can't hold as it is (spaces, brackets), or that marks text.</summary>
    [GeneratedRegex(@"[^\p{L}\p{N}._-]+")]
    private static partial Regex Unplain();

    /// <summary>Where a pasted image goes: the document's <c>:imagesdir:</c> (AsciiDoc), else <c>images/</c>,
    /// and what the document puts before its name. Null when that folder is outside the document's:
    /// a document's own attribute never picks where a file is written outside it.</summary>
    public static (string Folder, string Prefix)? Place(string documentFolder, string documentText, bool markdown)
    {
        var imagesDir = markdown ? null : ImagesDir().Match(documentText) is { Success: true } m ? m.Groups[1].Value.Trim() : null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(documentFolder)); // keeps C:\ and / whole
        var folder = Path.GetFullPath(Path.Combine(root, imagesDir ?? "images"));
        var names = FilePaths.Comparison;
        if (!Path.EndsInDirectorySeparator(folder)) folder += Path.DirectorySeparatorChar;
        if (!folder.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, names))
            return null;
        folder = Path.TrimEndingDirectorySeparator(folder);
        return (folder, imagesDir is null ? "images/" : "");
    }

    /// <summary>The macro or Markdown that shows <paramref name="target"/>: a block of its own on
    /// an empty line, else inline.</summary>
    public static string Reference(string target, bool markdown, bool ownLine) =>
        markdown ? $"![]({target})" : ownLine ? $"image::{target}[]" : $"image:{target}[]";

    // ponytail: the value as written; one built from {attributes} isn't resolved.
    [GeneratedRegex(@"^:imagesdir:[ \t]*(\S.*?)[ \t\r]*$", RegexOptions.Multiline)]
    private static partial Regex ImagesDir();
}
