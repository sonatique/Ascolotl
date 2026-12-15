using Avalonia.Input;
using Avalonia.Input.Platform;
using Ascolotl.App.Views;
using Ascolotl.Core.Resources;
using Ascolotl.Export;

namespace Ascolotl.App.Services;

/// <summary>Formatted text pasted into an AsciiDoc document, as AsciiDoc.</summary>
internal static class PastedFormats
{
    /// <summary>Pastes the text without its formats.</summary>
    public static KeyGesture TextOnly => CommandKey.OnPlatform(new KeyGesture(Key.V, KeyModifiers.Control | KeyModifiers.Shift));

    /// <summary>The clipboard's formatted text as AsciiDoc, or null when its plain text is what to paste.</summary>
    public static async Task<PastedHtml.Result?> ReadAsync(IClipboard clipboard)
    {
        try
        {
            var format = DataFormat.CreateBytesPlatformFormat(ClipboardHtml.PlatformFormat);
            if (await clipboard.TryGetValueAsync(format) is not { Length: > 0 } bytes) return null;
            var plain = await clipboard.TryGetTextAsync();
            return await Task.Run(() => PastedHtml.ToAsciiDoc(ClipboardHtml.Read(bytes), plain));
        }
        catch (Exception)
        {
            return null; // another program's HTML: whatever is wrong with it, its text still pastes
        }
    }

    /// <summary>The status line after such a paste: what was left out, or how to paste the text alone.</summary>
    public static string Status(PastedHtml.Result pasted) => pasted.ImagesLeftOut > 0
        ? string.Format(Strings.StatusPastedImagesLeftOut, pasted.ImagesLeftOut)
        : string.Format(Strings.StatusPastedFormatted, CommandKey.Text("Ctrl+Shift+V"));
}
