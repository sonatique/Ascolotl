using AdocNet.Converters.Pdf;
using Ascolotl.App.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;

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
}
