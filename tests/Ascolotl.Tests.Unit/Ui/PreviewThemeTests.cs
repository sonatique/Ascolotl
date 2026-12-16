using Ascolotl.App.Services;
using Ascolotl.App.Views.Assist;
using Ascolotl.Core.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using static Ascolotl.Tests.Unit.Ui.PreviewEditingTests;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class PreviewThemeTests
{
    /// <summary>The page's text takes the theme's colour, light on the dark page,
    /// so notes, code blocks and table headers must be dark boxes there.</summary>
    [AvaloniaFact]
    public void DarkTheme_DarkensTheBoxesUnderThePagesText()
    {
        var app = Application.Current!;
        var before = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            var (window, vm) = Open("NOTE: noted\n\n----\nsome code\n----\n\n|===\n| Head\n\n| cell\n|===\n", EditorMode.Wysiwyg);
            foreach (var text in new[] { "NOTE", "some code", "Head" })
                Assert.True(Luminance(BoxUnder(window, text)) > 0.85, $"{text}: light box on the light page");

            app.RequestedThemeVariant = ThemeVariant.Dark; // the page re-renders with the dark look
            Pump(window);
            foreach (var text in new[] { "NOTE", "some code", "Head" })
                Assert.True(Luminance(BoxUnder(window, text)) < 0.25, $"{text}: dark box on the dark page");

            // Page Preview's pages are paper: light boxes and black text, also in the dark theme.
            vm.PagePreview = true;
            for (var i = 0; i < 250 && !Paper(window); i++) // the pages laid out, off the UI thread
            {
                Thread.Sleep(20);
                Pump(window);
            }
            Assert.True(Luminance(BoxUnder(window, "NOTE")) > 0.85, "NOTE: light box on paper");
            var noted = Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => PageSpelling.ShownText(t).Trim() == "noted");
            Assert.True(Luminance(((ISolidColorBrush)noted.Foreground!).Color) < 0.2, "black text on paper");
        }
        finally
        {
            app.RequestedThemeVariant = before;
        }
    }

    /// <summary>A style's page is paper in the light theme and a dark page in the dark one,
    /// where the style's navy heading reads light blue.</summary>
    [AvaloniaFact]
    public void DarkTheme_TurnsTheStyledPageDark()
    {
        var app = Application.Current!;
        var before = app.RequestedThemeVariant;
        var dir = Directory.CreateTempSubdirectory("ascolotl-style-").FullName;
        try
        {
            var theme = Path.Combine(dir, "navy.yml");
            File.WriteAllText(theme, "extends: default\nheading:\n  font-color: '#000099'\n");
            app.RequestedThemeVariant = ThemeVariant.Light;
            var (window, vm) = Open("== Section\n\nSome text.\n", EditorMode.Wysiwyg);
            vm.StylePath = theme;
            Pump(window);
            Assert.Equal(Colors.White, BoxUnder(window, "Some text."));

            app.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(window);
            Assert.Equal(PreviewStyle.DarkPaper, BoxUnder(window, "Some text."));
            var heading = ((ISolidColorBrush)Shown(window, "Section").Foreground!).Color;
            Assert.True(heading.B > heading.R + 60 && Luminance(heading) > 0.6, $"light blue heading, not {heading}");
        }
        finally
        {
            app.RequestedThemeVariant = before;
            Directory.Delete(dir, true);
        }
    }

    /// <summary>On the dark page, built-in or styled, images sit on a light ground: a diagram
    /// drawn black on transparent stays visible. Paper needs none.</summary>
    [AvaloniaFact]
    public void DarkTheme_PutsImagesOnALightGround()
    {
        var style = new AdocNet.Converters.Pdf.PdfRenderOptions();
        foreach (var theme in new[] { PreviewStyle.DarkTheme(), PreviewStyle.ThemeFor(style, dark: true) })
            Assert.Equal(PreviewStyle.DarkInk, ((ISolidColorBrush)theme.ImageBackground!).Color);
        Assert.Null(PreviewStyle.ThemeFor(style, dark: false).ImageBackground);
    }

    /// <summary>Code has the PDF's colours, built-in look or styled, lighter on the dark page; its words are found as before.</summary>
    [AvaloniaFact]
    public void Code_IsColoured_AndReadableOnTheDarkPage()
    {
        var app = Application.Current!;
        var before = app.RequestedThemeVariant;
        try
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            var (window, _) = Open("[source,csharp]\n----\nvar x = \"a\"; // so\n----\n", EditorMode.Wysiwyg);
            Color Of(string word) => ((ISolidColorBrush)Shown(window, "var x = \"a\"; // so").Inlines!.OfType<Run>().Single(r => r.Text!.Trim() == word).Foreground!).Color;
            var keyword = AdocNet.Converters.Pdf.SyntaxColorScheme.Default.GetColor(AdocNet.Highlighting.TokenKind.Keyword)!.Value;
            Assert.Equal(Color.FromRgb((byte)Math.Round(keyword.R * 255), (byte)Math.Round(keyword.G * 255), (byte)Math.Round(keyword.B * 255)), Of("var"));

            app.RequestedThemeVariant = ThemeVariant.Dark;
            Pump(window);
            foreach (var word in new[] { "var", "\"a\"", "// so" })
                Assert.True(Luminance(Of(word)) > 0.5, $"{word}: {Of(word)}");
        }
        finally
        {
            app.RequestedThemeVariant = before;
        }
        var style = new AdocNet.Converters.Pdf.PdfRenderOptions();
        Assert.Equal(PreviewStyle.DarkTheme().SyntaxBrushes.Count, PreviewStyle.ThemeFor(style, dark: true).SyntaxBrushes.Count);
        Assert.NotEmpty(PreviewStyle.ThemeFor(style, dark: false).SyntaxBrushes);
    }

    [Fact]
    public void OnDarkPaper_TurnsLightnessOverAndKeepsHue()
    {
        Assert.Equal(PreviewStyle.DarkPaper, PreviewStyle.OnDarkPaper(Colors.White));
        Assert.Equal(PreviewStyle.DarkInk, PreviewStyle.OnDarkPaper(Colors.Black));
        // Darker ink on paper is lighter on the dark page.
        Assert.True(Luminance(PreviewStyle.OnDarkPaper(Color.Parse("#333333"))) > Luminance(PreviewStyle.OnDarkPaper(Color.Parse("#777777"))));
        var red = PreviewStyle.OnDarkPaper(Color.Parse("#B22222"));
        Assert.True(red.R > red.G + 60 && red.R > red.B + 60, $"still red: {red}");
        // Lightened, pure blue leaves sRGB: it gives up saturation and stays a readable blue.
        var blue = PreviewStyle.OnDarkPaper(Color.Parse("#0000FF"));
        Assert.True(blue.B > blue.R + 60 && Luminance(blue) > 0.55, $"readable blue: {blue}");
    }

    private static TextBlock Shown(Window window, string text) =>
        Preview(window).GetVisualDescendants().OfType<TextBlock>().First(t => PageSpelling.ShownText(t).Trim() == text);

    private static Color BoxUnder(Window window, string text) =>
        Shown(window, text).GetVisualAncestors().OfType<Border>().Select(b => b.Background).OfType<ISolidColorBrush>().First().Color;

    internal static bool Paper(Window window) =>
        Preview(window).GetVisualDescendants().OfType<Border>().Any(b => b.Background is ISolidColorBrush { Color: var c } && c == Colors.White);

    private static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255;
}
