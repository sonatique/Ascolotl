using AdocNet.Converters.Pdf;
using Ascolotl.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;

namespace Ascolotl.Tests.Unit.Ui;

/// <summary>The title sheet spaces its lines as the PDF does: the font's own line height plus
/// the theme's leading, so a tight line height never cuts glyphs off.</summary>
public sealed class TitlePageTextTests
{
    [AvaloniaFact]
    public void ATightTitleLineHeight_KeepsWholeGlyphs()
    {
        var style = new PdfRenderOptions { TitlePage = new PdfTitlePageOptions() }; // title line-height 0.9
        var document = AdocNet.Parser.AdocParser.Parse("= Brief gyp\n:title-page:\n").Document;
        var sheet = (Canvas)PreviewTitlePage.Build(style, document, dark: false)!;
        var title = sheet.Children.OfType<StackPanel>().Single().Children.OfType<TextBlock>().First();
        var plain = new TextBlock { Text = title.Text, FontSize = title.FontSize, FontWeight = title.FontWeight, FontStyle = title.FontStyle };
        title.Measure(Size.Infinity);
        plain.Measure(Size.Infinity);

        var pdfHeight = plain.DesiredSize.Height + (0.9 - 1) * title.FontSize; // the font's line height plus the leading
        Assert.InRange(title.DesiredSize.Height, pdfHeight - 1, pdfHeight + 1); // layout rounds to whole pixels
        Assert.False(title.ClipToBounds);
    }

    /// <summary>On the dark page the logo, often black on a transparent ground, keeps a light one.</summary>
    [AvaloniaFact]
    public void TheLogo_HasALightGroundOnlyOnTheDarkPage()
    {
        var logo = Path.Combine(Directory.CreateTempSubdirectory("ascolotl-logo-").FullName, "logo.png");
        File.WriteAllBytes(logo, Convert.FromBase64String( // a 2x1 PNG
            "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8DAwPAfAAcAAf9+CLHQAAAAAElFTkSuQmCC"));
        try
        {
            var style = new PdfRenderOptions { TitlePage = new PdfTitlePageOptions { LogoImagePath = logo } };
            var document = AdocNet.Parser.AdocParser.Parse("= Brief\n:title-page:\n").Document;

            var dark = ((Canvas)PreviewTitlePage.Build(style, document, dark: true)!).Children.OfType<Border>().Single();
            Assert.Equal(PreviewStyle.DarkInk, ((ISolidColorBrush)dark.Background!).Color);
            Assert.IsType<Image>(dark.Child);
            Assert.Single(((Canvas)PreviewTitlePage.Build(style, document, dark: false)!).Children.OfType<Image>());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(logo)!, true);
        }
    }
}
