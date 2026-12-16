using AdocNet.Avalonia;
using AdocNet.Converters.Pdf;
using AdocNet.Highlighting;
using AdocNet.Layout;
using Ascolotl.Export;
using Avalonia.Media;

namespace Ascolotl.App.Services;

/// <summary>
/// Maps the active style (asciidoctor-pdf theme) onto the live preview, so
/// Split and WYSIWYG show the colours, sizes and text width of the export;
/// in the dark theme, on a dark page.
/// </summary>
public static class PreviewStyle
{
    /// <summary>Theme sizes are PDF points; Avalonia lays out in 1/96 inch.</summary>
    public const double DipPerPoint = 96.0 / 72.0;

    private static (string Key, DateTime Stamp, PdfRenderOptions Options)? _cache;
    private static DateTime _cacheCheckedAt;
    private static string? _cacheCheckedKey;

    /// <summary>
    /// The style for a document (its :pdf-theme:, else the user's default),
    /// or null for the built-in look. Cached until the theme file changes, so
    /// editing the YAML shows up on the next render.
    /// </summary>
    public static PdfRenderOptions? Load(
        string? defaultStylePath, IReadOnlyDictionary<string, string> attributes, string docDir)
    {
        try
        {
            var path = PdfThemeResolver.ResolveThemePath(attributes, docDir, defaultStylePath);
            if (path is null)
                return null;

            // The font root also depends on the document's folder and :pdf-fontsdir:.
            var key = $"{path}\n{docDir}\n{attributes.GetValueOrDefault("pdf-fontsdir")}";
            if (_cache is { } cached && cached.Key == key && _cacheCheckedKey == key
                && DateTime.UtcNow - _cacheCheckedAt < TimeSpan.FromSeconds(1))
                return cached.Options;
            if (!File.Exists(path))
                return null;
            var stamp = Ascolotl.Core.Services.TextFile.WriteTime(path);
            _cacheCheckedKey = key;
            _cacheCheckedAt = DateTime.UtcNow;
            if (_cache is { } c && c.Key == key && c.Stamp == stamp)
                return c.Options;

            var options = PdfThemeResolver.Load(path, attributes, docDir);
            _cache = (key, stamp, options);
            return options;
        }
        catch (Exception)
        {
            // A broken theme must not take the preview down; export reports it.
            return null;
        }
    }

    /// <summary>The styled page in the dark theme: App.axaml's dark ForgeBgSurfaceBrush, a shade above the preview's background.</summary>
    public static readonly Color DarkPaper = Color.FromRgb(0x26, 0x23, 0x21);

    /// <summary>The ink on <see cref="DarkPaper"/>: App.axaml's dark ForgeTextBrush.</summary>
    public static readonly Color DarkInk = Color.FromRgb(0xF5, 0xF2, 0xEE);

    /// <summary>The built-in look on paper: the renderer's own, with code in the exports' colours.</summary>
    public static AvaloniaRenderTheme LightTheme() => new() { SyntaxBrushes = CodeBrushes(dark: false) };

    /// <summary>The built-in look on a dark page: the text takes the page's light colour, so its boxes are dark.</summary>
    public static AvaloniaRenderTheme DarkTheme() => new()
    {
        SyntaxBrushes = CodeBrushes(dark: true),
        LinkBrush = Rgb(0x6C, 0xB6, 0xFF),
        CodeBlockBackground = Rgb(0x2A, 0x27, 0x24),
        CodeLanguageForeground = Rgb(0x8C, 0x86, 0x80),
        TableBorderBrush = Rgb(0x4A, 0x45, 0x40),
        TableHeaderBackground = Rgb(0x2E, 0x2A, 0x27),
        ThematicBreakBrush = Rgb(0x4A, 0x45, 0x40),
        DescriptionTermForeground = Rgb(0xD6, 0xD1, 0xCB),
        QuoteBorderBrush = Rgb(0x4A, 0x45, 0x40),
        QuoteAttributionForeground = Rgb(0xA0, 0x9A, 0x93),
        ImageBackground = new SolidColorBrush(DarkInk), // a picture drawn for paper, black on transparent, keeps a light ground
        AdmonitionPalettes = new Dictionary<AdmonitionKind, AdmonitionPalette>
        {
            [AdmonitionKind.Note] = new(Color.FromRgb(70, 130, 180), Color.FromRgb(0x1C, 0x26, 0x31), Color.FromRgb(0x86, 0xB8, 0xE8)),
            [AdmonitionKind.Tip] = new(Color.FromRgb(60, 150, 120), Color.FromRgb(0x1A, 0x2A, 0x23), Color.FromRgb(0x72, 0xCF, 0xA2)),
            [AdmonitionKind.Warning] = new(Color.FromRgb(210, 160, 50), Color.FromRgb(0x30, 0x28, 0x18), Color.FromRgb(0xE8, 0xC0, 0x68)),
            [AdmonitionKind.Important] = new(Color.FromRgb(210, 120, 50), Color.FromRgb(0x31, 0x23, 0x1A), Color.FromRgb(0xF0, 0xA0, 0x60)),
            [AdmonitionKind.Caution] = new(Color.FromRgb(200, 60, 60), Color.FromRgb(0x32, 0x1C, 0x1C), Color.FromRgb(0xF0, 0x80, 0x80)),
        },
    };

    // Punctuation keeps the text's colour: its grey hardly shows, and every bracket would be a run of its own to lay out.
    private static Dictionary<TokenKind, IBrush> CodeBrushes(bool dark) =>
        Enum.GetValues<TokenKind>().Where(kind => kind is not (TokenKind.Plain or TokenKind.Punctuation))
            .ToDictionary(kind => kind, kind => Brush(SyntaxColorScheme.Default.GetColor(kind), dark)!);

    private static SolidColorBrush Rgb(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));

    private static (PdfRenderOptions Options, bool Dark, AvaloniaRenderTheme Theme)? _themeCache;

    /// <summary>The preview theme for a style, on paper or, when <paramref name="dark"/>,
    /// on <see cref="DarkPaper"/>; the same instance while both are unchanged, so its fonts
    /// are read once and a re-render can keep the visuals drawn with it.</summary>
    public static AvaloniaRenderTheme ThemeFor(PdfRenderOptions o, bool dark)
    {
        if (_themeCache is { } c && ReferenceEquals(c.Options, o) && c.Dark == dark)
            return c.Theme;
        var theme = dark ? DarkTheme() : LightTheme();
        theme.BodyFont = Font(o.FontPath);
        theme.HeadingFont = Font(o.HeadingFontPath);
        theme.BodyForeground = Brush(o.BodyColor, dark);
        theme.FallbackHeadingForeground = Brush(o.HeadingColor, dark);
        theme.HeadingForegrounds = [Brush(o.Heading2Color, dark), Brush(o.Heading3Color, dark), Brush(o.Heading4Color, dark), Brush(o.Heading5Color, dark)];
        theme.TableHeaderForeground = Brush(o.TableHeaderFontColor, dark);
        theme.DocumentTitleFontSize = o.TitleFontSize * DipPerPoint;
        theme.BodyFontSize = o.FontSize * DipPerPoint;
        theme.HeadingFontSizes = [.. new[] { o.Heading2FontSize, o.Heading3FontSize, o.Heading4FontSize, o.Heading5FontSize }
            .Select(s => (s ?? o.FontSize) * DipPerPoint)];
        if (Font(o.MonoFontPath) is { } mono) theme.MonospaceFont = mono;
        if (Brush(o.LinkColor, dark) is { } link) theme.LinkBrush = link;
        if (Brush(o.CodeBackground, dark) is { } code) theme.CodeBlockBackground = code;
        if (Brush(o.TableBorderColor, dark) is { } border) theme.TableBorderBrush = border;
        if (Brush(o.TableHeaderBackground, dark) is { } header) theme.TableHeaderBackground = header;
        _themeCache = (o, dark, theme);
        return theme;
    }

    /// <summary>The theme's font as an Avalonia family, by name; null when unreadable.</summary>
    // ponytail: Avalonia 11.3 cannot load file:// font URIs ("Could not create
    // glyphTypeface"), so this names the family: right for installed fonts, falls
    // back to the default font otherwise. Register a font collection if themes ship
    // their own uninstalled fonts.
    public static FontFamily? Font(string? path)
        => !string.IsNullOrEmpty(path) && TrueTypeFontInfo.ReadFamilyName(path) is { } name
            ? new FontFamily(name)
            : null;

    /// <summary>The theme's colour; when <paramref name="dark"/>, moved onto <see cref="DarkPaper"/>.</summary>
    public static IBrush? Brush(PdfColor? color, bool dark = false)
    {
        if (color is not { } c) return null;
        var rgb = Color.FromRgb(Byte(c.R), Byte(c.G), Byte(c.B));
        return new SolidColorBrush(dark ? OnDarkPaper(rgb) : rgb);
    }

    private static byte Byte(float channel) => (byte)Math.Round(Math.Clamp(channel, 0f, 1f) * 255);

    /// <summary>
    /// A colour chosen for white paper, moved onto <see cref="DarkPaper"/>: its lightness
    /// (OKLab, which follows the eye) turned over, so white becomes the dark page and black
    /// its light ink, while its hue is kept: navy headings become light blue.
    /// </summary>
    public static Color OnDarkPaper(Color color)
    {
        var (l, a, b) = OkLab(color);
        var (paperL, paperA, paperB) = OkLab(DarkPaper);
        var (inkL, inkA, inkB) = OkLab(DarkInk);
        // 0 on white, 1 on black. The curve lifts the colours in between: a straight
        // turn-over halves every contrast, and grey body text reads dim.
        var t = Math.Pow(Math.Clamp(1 - l, 0, 1), 0.6);
        l = paperL + t * (inkL - paperL);
        // The page's and ink's own warm tint, so white is the page and black the ink exactly.
        a += paperA + t * (inkA - paperA);
        b += paperB + t * (inkB - paperB);
        // A light blue or red can fall outside sRGB: give up saturation, never lightness or hue.
        double keep = 1, lo = 0, hi = 1;
        if (!InGamut(l, a, b))
        {
            for (var i = 0; i < 20; i++)
            {
                keep = (lo + hi) / 2;
                if (InGamut(l, a * keep, b * keep)) lo = keep; else hi = keep;
            }
            keep = lo;
        }
        var (r, g, bl) = LinearRgb(l, a * keep, b * keep);
        return Color.FromRgb(Encode(r), Encode(g), Encode(bl));
    }

    // OKLab from linear sRGB and back (Björn Ottosson, https://bottosson.github.io/posts/oklab/).
    private static (double L, double A, double B) OkLab(Color c)
    {
        double r = Decode(c.R), g = Decode(c.G), b = Decode(c.B);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    private static (double R, double G, double B) LinearRgb(double lightness, double a, double b)
    {
        var l = Math.Pow(lightness + 0.3963377774 * a + 0.2158037573 * b, 3);
        var m = Math.Pow(lightness - 0.1055613458 * a - 0.0638541728 * b, 3);
        var s = Math.Pow(lightness - 0.0894841775 * a - 1.2914855480 * b, 3);
        return (4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
    }

    private static bool InGamut(double l, double a, double b)
    {
        var (r, g, bl) = LinearRgb(l, a, b);
        const double e = 1e-6;
        return r is >= -e and <= 1 + e && g is >= -e and <= 1 + e && bl is >= -e and <= 1 + e;
    }

    private static double Decode(byte channel)
    {
        var c = channel / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte Encode(double linear)
    {
        var c = Math.Clamp(linear, 0, 1);
        c = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
        return (byte)Math.Round(c * 255);
    }
}
