using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Ascolotl.Core.Editing.Assist;
using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;
using Ascolotl.Export;

namespace Ascolotl.Tests.Unit;

/// <summary>Every interface text is translated, formats, and has a unique access key.</summary>
public sealed partial class LocalizationTests
{
    private static readonly string Src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src"));
    private static readonly string Resources = Path.Combine(Src, "Ascolotl.Core", "Resources");

    public static IEnumerable<object[]> Translations() =>
        UiLanguage.Codes.Where(c => c != "en").Select(c => new object[] { c });

    private static Dictionary<string, string> Read(string file) =>
        XDocument.Load(Path.Combine(Resources, file)).Root!.Elements("data")
            .ToDictionary(d => d.Attribute("name")!.Value, d => d.Element("value")?.Value ?? "");

    [Theory]
    [MemberData(nameof(Translations))]
    public void Translation_HasEveryKey_WithTheSamePlaceholders(string code)
    {
        var english = Read("Strings.resx");
        var translated = Read($"Strings.{code}.resx");

        Assert.Empty(english.Keys.Except(translated.Keys));
        Assert.Empty(translated.Keys.Except(english.Keys));
        foreach (var (key, text) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(translated[key]), $"{code}: {key} is empty");
            Assert.True(Placeholders(text).SetEquals(Placeholders(translated[key])), $"{code}: {key} placeholders differ");
            Assert.True(HasAccessKey(text) == HasAccessKey(translated[key]), $"{code}: {key} access key");
        }
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Translation_LoadsAndFormats(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        Assert.NotEqual(Strings.Ready, Strings.ResourceManager.GetString(nameof(Strings.Ready), culture));
        foreach (var (key, text) in Read("Strings.resx"))
        {
            var value = Strings.ResourceManager.GetString(key, culture)!;
            var count = Placeholders(text).Select(p => int.Parse(PlaceholderIndex().Match(p).Groups[1].Value)).DefaultIfEmpty(-1).Max() + 1;
            if (count > 0)
                _ = string.Format(culture, value, Enumerable.Repeat<object>(1, count).ToArray()); // throws on a broken format
        }
    }

    /// <summary>Catches catalog or scanner entries written as English literals instead of Strings keys.</summary>
    [Theory]
    [MemberData(nameof(Translations))]
    public void SyntaxCatalog_FollowsTheInterfaceLanguage(string code)
    {
        var english = AsciiDocAssistCatalog.ReferenceItems;
        var scannedEnglish = AsciiDocDocScanner.Scan("[[a]]\n:x: 1\n");
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
        try
        {
            var translated = AsciiDocAssistCatalog.ReferenceItems;
            Assert.Equal(english.Count, translated.Count);
            for (var i = 0; i < english.Count; i++)
            {
                Assert.True(english[i].Label != translated[i].Label, $"{code}: label of {english[i].Trigger} is not translated");
                Assert.True(english[i].Description != translated[i].Description, $"{code}: description of {english[i].Trigger} is not translated");
            }
            var scanned = AsciiDocDocScanner.Scan("[[a]]\n:x: 1\n");
            Assert.NotEqual(scannedEnglish.Anchors[0].Description, scanned.Anchors[0].Description);
            Assert.NotEqual(scannedEnglish.Attributes[0].Description, scanned.Attributes[0].Description);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void Layouts_HoldNoHardCodedText()
    {
        var literal = LiteralText();
        var found = Directory.GetFiles(Path.Combine(Src, "Ascolotl.App"), "*.axaml", SearchOption.AllDirectories)
            .SelectMany(f => literal.Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value}"))
            .ToList();
        Assert.Empty(found);
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void KeyNames_NameTheModifiersAsTheMenusDo(string code)
    {
        // The menus write keys with Avalonia's names (Ctrl, Shift), in every language: so do the texts.
        var localized = Read($"Strings.{code}.resx").Where(t => LocalizedModifier().IsMatch(t.Value)).Select(t => t.Key);
        Assert.Empty(localized);
    }

    [GeneratedRegex(@"\b(Strg|Umschalt|Maj|Mayús|Maiusc)\+")]
    private static partial Regex LocalizedModifier();

    public static IEnumerable<object[]> Languages() => UiLanguage.Codes.Select(c => new object[] { c });

    [Theory]
    [MemberData(nameof(Languages))]
    public void Menus_HaveUniqueAccessKeysAtEachLevel(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        XNamespace ns = "https://github.com/avaloniaui";
        var menus = XDocument.Load(Path.Combine(Src, "Ascolotl.App", "Views", "AppMenus.axaml"));
        var clashes = new List<string>();
        foreach (var parent in menus.Descendants().Where(e => e.Elements(ns + "MenuItem").Any()))
        {
            var keys = parent.Elements(ns + "MenuItem")
                .Select(i => ResourceKey().Match(i.Attribute("Header")?.Value ?? ""))
                .Where(m => m.Success)
                .Select(m => Strings.ResourceManager.GetString(m.Groups[1].Value, culture)!)
                .Select(h => AccessKey().Match(h))
                .Where(m => m.Success)
                .GroupBy(m => char.ToLowerInvariant(m.Groups[1].Value[0]))
                .Where(g => g.Count() > 1);
            clashes.AddRange(keys.Select(g => $"'{g.Key}' in {string.Join(", ", g.Select(m => m.Value))}"));
        }
        Assert.Empty(clashes);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void UserManual_IsTheRepositoryCopy_InTheInterfaceLanguage(string code)
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
        try
        {
            Assert.Equal(code, UserManual.Language);
            Assert.Equal(File.ReadAllText(Path.Combine(Src, "..", "docs", "manual", $"manual.{code}.adoc")), UserManual.Text);
            Assert.Equal(Strings.UserManualTitle + ".adoc", Path.GetFileName(UserManual.FilePath));
            var parsed = DocumentParser.Parse(UserManual.Text, markdown: false, basePath: null);
            Assert.Empty(parsed.Diagnostics); // it opens with no problem to show
            Assert.Null(PdfThemeResolver.ResolveThemePath(parsed.Document.Attributes, Path.GetTempPath(), "mine.yml")); // the built-in style, whatever the user's
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData(false, "syntax-examples.adoc")]
    [InlineData(true, "syntax-examples.md")]
    public void SyntaxExamples_AreTheRepositoryCopies_AndOpenWithNoProblem(bool markdown, string file)
    {
        var text = SyntaxExamples.Text(markdown);
        Assert.Equal(File.ReadAllText(Path.Combine(Src, "..", "docs", "examples", file)), text);
        var parsed = DocumentParser.Parse(text, markdown, basePath: null);
        Assert.Empty(parsed.Diagnostics);
        if (!markdown) Assert.NotNull(WithId(parsed.Document, "tables")); // the examples' link to the tables lands
    }

    private static AdocNet.Ast.BlockNode? WithId(AdocNet.Ast.AstNode node, string id) => node is AdocNet.Ast.BlockNode { Id: var own } block && own == id
        ? block
        : node.Children.Select(child => WithId(child, id)).FirstOrDefault(found => found is not null);

    [Theory]
    [MemberData(nameof(Translations))]
    public void UserManual_Translation_HasTheEnglishChapters(string code)
    {
        var english = UserManual.Read("en");
        var translated = UserManual.Read(code);
        Assert.NotEqual(english, translated);
        Assert.Equal(Headings().Matches(english).Select(m => m.Value), Headings().Matches(translated).Select(m => m.Value));
    }

    /// <summary>A menu path in the manual, *File → Open*, names the menus as they read in its language.</summary>
    [Theory]
    [MemberData(nameof(Languages))]
    public void UserManual_MenuPaths_UseTheInterfaceLabels(string code)
    {
        var labels = Read(code == "en" ? "Strings.resx" : $"Strings.{code}.resx").Values
            .Select(v => v.Replace("_", "").TrimEnd('.', '…')) // no access key, no "..."
            .ToHashSet();
        var unknown = MenuPath().Matches(UserManual.Read(code))
            .SelectMany(m => m.Groups[1].Value.Split(" → "))
            .Where(segment => !labels.Contains(segment))
            .ToList();
        Assert.Empty(unknown);
    }

    [GeneratedRegex(@"^=+ ", RegexOptions.Multiline)] private static partial Regex Headings();
    [GeneratedRegex(@"\*([^*\n]+ → [^*\n]+)\*")] private static partial Regex MenuPath();

    private static HashSet<string> Placeholders(string text) => [.. NumberedPlaceholder().Matches(text).Select(m => m.Value)];

    private static bool HasAccessKey(string text) => AccessKey().IsMatch(text);

    [GeneratedRegex(@"\{\d+(?::[^}]*)?\}")] private static partial Regex NumberedPlaceholder();
    [GeneratedRegex(@"^\{(\d+)")] private static partial Regex PlaceholderIndex();
    [GeneratedRegex(@"(?<!_)_([^_\s])")] private static partial Regex AccessKey();
    [GeneratedRegex(@"Strings\.(\w+)\}")] private static partial Regex ResourceKey();
    [GeneratedRegex(@"\b(Text|Header|Content|ToolTip\.Tip|Title|Watermark|PlaceholderText|AutomationProperties\.Name)=""[^""{]*[A-Za-z][^""]*""")] private static partial Regex LiteralText();
}
