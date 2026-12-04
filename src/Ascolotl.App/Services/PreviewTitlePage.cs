using AdocNet.Ast;
using AdocNet.Converters.Pdf;
using Ascolotl.Export;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Svg.Skia;

namespace Ascolotl.App.Services;

/// <summary>
/// The styled preview's title page: a page-sized sheet laid out from the
/// theme's <c>title-page</c> keys (background, logo, title, subtitle, authors,
/// revision) with the same positions as the PDF export. Text metrics are
/// Avalonia's, so line breaks can differ slightly from the PDF.
/// </summary>
public static class PreviewTitlePage
{
    private const double Dip = PreviewStyle.DipPerPoint;

    /// <summary>The title sheet for <paramref name="document"/>, on paper or, when
    /// <paramref name="dark"/>, on <see cref="PreviewStyle.DarkPaper"/>; null when the
    /// theme defines no title page.</summary>
    public static Control? Build(PdfRenderOptions o, DocumentNode document, bool dark)
    {
        if (o.TitlePage is not { } tp || document.Title is null)
            return null;

        double pageW = o.PageWidth * Dip, pageH = o.PageHeight * Dip;
        double left = o.MarginLeft * Dip, contentW = (o.PageWidth - o.MarginLeft - o.MarginRight) * Dip;
        var background = tp.BackgroundImagePath is { } bg ? LoadImage(bg) : null;
        // A background picture covers the page, and the theme chose its text colours for it.
        dark &= background is null;
        var sheet = new Canvas
        {
            Width = pageW, Height = pageH, ClipToBounds = true,
            Background = dark ? new SolidColorBrush(PreviewStyle.DarkPaper) : Brushes.White,
        };

        if (background is not null)
            sheet.Children.Add(new Image { Source = background, Width = pageW, Height = pageH, Stretch = Stretch.Fill });

        if (tp.LogoImagePath is { } logoPath && LoadImage(logoPath) is { } logo && logo.Size.Width > 0)
        {
            double width = Math.Min(tp.LogoWidth is { } lw ? lw * Dip : logo.Size.Width, contentW);
            double height = width * logo.Size.Height / logo.Size.Width;
            double x = (tp.LogoAlignment ?? tp.Alignment) switch
            {
                PdfAlignment.Right => left + contentW - width,
                PdfAlignment.Center => left + (contentW - width) / 2,
                _ => left,
            };
            var image = new Image { Source = logo, Width = width, Height = height, Stretch = Stretch.Uniform };
            // On the dark page the logo keeps a light ground, as the body's images do.
            Control placed = dark ? new Border { Background = new SolidColorBrush(PreviewStyle.DarkInk), Child = image } : image;
            Canvas.SetLeft(placed, x);
            Canvas.SetTop(placed, TitlePageLayout.ResolveTop(tp.LogoTop, o) * Dip);
            sheet.Children.Add(placed);
        }

        var (main, subtitle) = TitlePageLayout.Partition(document.Title, document.Attributes);
        var blocks = new StackPanel { Width = contentW };
        blocks.Children.Add(Text(main, tp.Title, tp.Alignment, o, dark));
        if (subtitle is not null)
            blocks.Children.Add(Text(subtitle, tp.Subtitle, tp.Alignment, o, dark));
        if (TitlePageLayout.AuthorLine(document.Attributes) is { } authors)
            blocks.Children.Add(Text(authors, tp.Authors, tp.Alignment, o, dark));
        if (TitlePageLayout.RevisionLine(document.Attributes) is { } revision)
            blocks.Children.Add(Text(revision, tp.Revision, tp.Alignment, o, dark));

        Canvas.SetLeft(blocks, left);
        Canvas.SetTop(blocks, (tp.Title.Top is { } top ? TitlePageLayout.ResolveTop(top, o) : o.MarginTop) * Dip);
        sheet.Children.Add(blocks);
        return sheet;
    }

    private static TextBlock Text(string text, PdfTitlePageText style, PdfAlignment alignment, PdfRenderOptions o, bool dark)
    {
        double size = (style.FontSize ?? o.FontSize) * Dip;
        var block = new TextBlock
        {
            Text = TitlePageLayout.TitlePageText(text),
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            // As in the PDF, each line keeps the font's own height and the theme's line height
            // adds leading, (line-height - 1) × size, negative when tight. A LineHeight of
            // line-height × size is shorter than the glyphs, and the box cut their bottoms off.
            LineSpacing = size * ((style.LineHeight ?? o.LineSpacing) - 1),
            ClipToBounds = false, // a very tight line height still draws whole glyphs, as the PDF does
            FontWeight = style.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = style.Italic ? FontStyle.Italic : FontStyle.Normal,
            Foreground = PreviewStyle.Brush(style.Color ?? o.BodyColor, dark)
                ?? (dark ? new SolidColorBrush(PreviewStyle.DarkInk) : Brushes.Black),
            Margin = new Thickness(0, style.MarginTop * Dip, 0, style.MarginBottom * Dip),
            TextAlignment = alignment switch
            {
                PdfAlignment.Right => TextAlignment.Right,
                PdfAlignment.Center => TextAlignment.Center,
                _ => TextAlignment.Left,
            },
        };
        if (PreviewStyle.Font(style.FontPath ?? o.FontPath) is { } font)
            block.FontFamily = font;
        return block;
    }

    /// <summary>SVG, PNG or JPEG as an Avalonia image; null when missing or unreadable.</summary>
    internal static IImage? LoadImage(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            if (path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                // The SVG library fetches the files and web addresses an SVG links to.
                // A logo needs none, and a document's theme must not reach out.
                if (System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(path),
                        @"(href\s*=\s*[""']|url\(\s*[""']?)\s*(?!#|data:)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return null;
                return new SvgImage { Source = SvgSource.Load(path, null, null) };
            }
            return new Bitmap(path);
        }
        catch (Exception)
        {
            // A broken image must not take the preview down; the export reports it.
            return null;
        }
    }
}
