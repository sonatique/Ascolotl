using System.Reflection;
using System.Text.Json;
using Ascolotl.App.Services;
using Ascolotl.App.Views;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;
using Ascolotl.Tests.Unit.Mocks;
using Ascolotl.Core.ViewModels;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using AvaloniaEdit;

namespace Ascolotl.Tests.Unit.Ui;

public sealed class AboutDialogTests
{
    [Theory]
    [InlineData("0.0.1+d1b4336a94c29062a91ea18fd4bcc2940337c956", "0.0.1 (d1b4336)")]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("1.2.0+abc", "1.2.0 (abc)")]
    [InlineData(null, "?")]
    public void Version_ShowsTheCommitShort(string? informational, string label)
        => Assert.Equal(label, AboutDialog.VersionLabel(informational));

    [AvaloniaFact]
    public void Links_Source_Store_AndSponsor()
    {
        var dialog = new AboutDialog();
        dialog.Show();
        var links = dialog.GetLogicalDescendants().OfType<HyperlinkButton>().ToList();

        Assert.Contains(links, l => l.NavigateUri == AppLinks.Source && l.IsVisible);
        Assert.Contains(links, l => l.NavigateUri?.ToString() == "https://apps.microsoft.com/detail/9P7D87ZZK47D" && l.IsVisible);
        Assert.Contains(dialog.GetLogicalDescendants().OfType<Button>(), b => b.Content as string == Strings.AboutSponsorLink);
        // GPL: an interactive program shows its copyright, licence and lack of warranty.
        Assert.Contains(Strings.AboutLicenseNotice,
            dialog.GetLogicalDescendants().OfType<TextBlock>().Single(t => t.Name == "LegalText").Text);
        dialog.Close();
    }

    [AvaloniaFact]
    public void Notices_NameEveryPackageTheAppShips_AndOpenFromTheAboutBox()
    {
        var notices = AboutDialog.ThirdPartyNotices().ReplaceLineEndings("\n"); // a Windows checkout may have CRLF
        var packages = AppPackages();
        Assert.Contains(packages, p => p.StartsWith("SkiaSharp ", StringComparison.Ordinal)); // the walk reached the native graphics stack
        var missing = packages.Where(package => !notices.Contains($"\n{package}\n", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"Run tools/notices/make_notices.py: no notice for {string.Join(", ", missing)}");
        Assert.Contains("JetBrains Mono", notices); // fonts shipped inside packages and the app
        Assert.Contains("Inter typeface", notices);

        var dialog = new AboutDialog();
        dialog.Show();
        Assert.DoesNotContain("@", dialog.FindControl<TextBlock>("LegalText")!.Text); // a name, not an email
        dialog.FindControl<HyperlinkButton>("NoticesLink")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var viewer = Assert.Single(dialog.OwnedWindows);
        Assert.Contains("SkiaSharp", Assert.IsAssignableFrom<TextEditor>(viewer.Content).Text);
        viewer.Close();
        dialog.Close();
    }

    /// <summary>The packages Ascolotl.App needs at run time, "id version", from this test's deps.json.</summary>
    private static IEnumerable<string> AppPackages()
    {
        using var deps = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            Assembly.GetExecutingAssembly().GetName().Name + ".deps.json")));
        var target = deps.RootElement.GetProperty("targets").EnumerateObject().First().Value;
        var libraries = deps.RootElement.GetProperty("libraries");
        var seen = new HashSet<string>();
        var app = typeof(AboutDialog).Assembly.GetName().Name + "/";
        var queue = new Queue<string>([target.EnumerateObject().Single(p => p.Name.StartsWith(app, StringComparison.Ordinal)).Name]);
        while (queue.TryDequeue(out var key))
        {
            if (!seen.Add(key) || !target.TryGetProperty(key, out var node)) continue;
            if (node.TryGetProperty("dependencies", out var children))
                foreach (var child in children.EnumerateObject())
                    queue.Enqueue($"{child.Name}/{child.Value.GetString()}");
        }
        return seen.Where(k => libraries.TryGetProperty(k, out var lib) && lib.GetProperty("type").GetString() == "package")
            .Select(k => k.Replace('/', ' ')).ToList();
    }

    [Theory]
    [InlineData("v1.0.1", "1.0.0", true)]
    [InlineData("v1.0.10", "1.0.9", true)] // as text, "1.0.10" sorts before "1.0.9"
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("v2.0.0", "10.0.0", false)] // as text, "2" sorts after "10"
    [InlineData("v1.0.0", "1.0.0", false)]
    [InlineData("v0.9.9", "1.0.0", false)]
    [InlineData("v1.1.0-beta", "1.0.0", false)]
    [InlineData("1.1.0", "1.0.0", false)]
    [InlineData("v1.1.0\n", "1.0.0", false)]
    [InlineData("v1.1", "1.0.0", false)]
    [InlineData(null, "1.0.0", false)]
    public void UpdateNotice_ComparesVersionsAsNumbers(string? tag, string current, bool newer)
        => Assert.Equal(newer, UpdateCheck.IsNewer(tag, Version.Parse(current)));

    [Fact]
    public void UpdateNotice_FlathubBuild_IsLeftToFlathub()
    {
        var outside = Environment.GetEnvironmentVariable("FLATPAK_ID");
        try
        {
            Environment.SetEnvironmentVariable("FLATPAK_ID", null);
            Assert.False(UpdateCheck.UpdatedByStore()); // a tarball: no package identity, no flatpak
            Environment.SetEnvironmentVariable("FLATPAK_ID", "io.github.sonatique.Ascolotl"); // as flatpak run sets it
            Assert.True(UpdateCheck.UpdatedByStore());
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLATPAK_ID", outside);
        }
    }

    [AvaloniaFact]
    public void UpdateNotice_GitHubBuildsOnly_NeverTheStoreBuild()
    {
        Assert.False(UpdateCheck.IsPackaged()); // the test run has no package identity
        Assert.True(new AppSettings().CheckForUpdates); // on until the user switches it off
        Assert.Equal(3, UpdateCheck.Current.ToString().Split('.').Length);
        var now = DateTime.UtcNow;
        AppSettings Settings() => new() { CheckForUpdates = true, LatestRelease = "v99.0.0" };

        // A store's build (Microsoft Store, Flathub): never due, nothing sent or saved, no notice and no switch.
        var store = Settings();
        var saves = 0;
        var storeCheck = new UpdateCheck(store, () => saves++, updatedByStore: true);
        Assert.False(UpdateCheck.IsDue(store, updatedByStore: true, now));
        Assert.True(storeCheck.CheckIfDueAsync().IsCompletedSuccessfully);
        Assert.Null(store.LastUpdateCheck);
        Assert.Equal(0, saves);
        Assert.Null(storeCheck.NewerRelease);
        var dialog = new AboutDialog(storeCheck);
        dialog.Show();
        Assert.False(dialog.FindControl<CheckBox>("UpdateCheckBox")!.IsVisible);
        Assert.False(dialog.FindControl<HyperlinkButton>("UpdateLink")!.IsVisible);
        dialog.Close();

        // A GitHub build: due once a day, and only when switched on.
        var github = Settings();
        Assert.True(UpdateCheck.IsDue(github, updatedByStore: false, now));
        github.LastUpdateCheck = now.AddHours(-23);
        Assert.False(UpdateCheck.IsDue(github, updatedByStore: false, now));
        github.LastUpdateCheck = now.AddDays(-1);
        Assert.True(UpdateCheck.IsDue(github, updatedByStore: false, now));
        github.CheckForUpdates = false;
        Assert.False(UpdateCheck.IsDue(github, updatedByStore: false, now));

        github.CheckForUpdates = true;
        github.LastUpdateCheck = now; // not due: opening the dialog or ticking the box sends nothing
        saves = 0;
        dialog = new AboutDialog(new UpdateCheck(github, () => saves++, updatedByStore: false));
        dialog.Show();
        var link = dialog.FindControl<HyperlinkButton>("UpdateLink")!;
        Assert.True(link.IsVisible);
        Assert.Equal(string.Format(Strings.AboutUpdateAvailable, "99.0.0"), link.Content);
        Assert.Equal(new Uri("https://github.com/sonatique/Ascolotl/releases/tag/v99.0.0"), link.NavigateUri);
        var box = dialog.FindControl<CheckBox>("UpdateCheckBox")!;
        Assert.True(box.IsVisible && box.IsChecked == true);
        Assert.Equal(0, saves); // showing the switch is not a change
        box.IsChecked = false;
        Assert.False(github.CheckForUpdates);
        Assert.False(link.IsVisible);
        box.IsChecked = true;
        Assert.True(github.CheckForUpdates && link.IsVisible);
        Assert.Equal(2, saves);
        dialog.Close();
    }

    [AvaloniaFact]
    public void HelpMenu_LinksToIssues_AndTheSponsorPage()
    {
        var help = new AppMenus().GetLogicalDescendants().OfType<MenuItem>().Single(m => m.Header as string == Strings.Help);
        var items = help.Items.OfType<MenuItem>().ToList();

        Assert.Equal("https://github.com/sonatique/Ascolotl/issues", AppLinks.Issues.ToString());
        Assert.Equal("https://buymeacoffee.com/sonatique", AppLinks.Sponsor.ToString());
        Assert.Contains(items, m => m.Header as string == Strings.MenuReportIssue && Equals(m.Tag, AppLinks.Issues));
        Assert.Contains(items, m => m.Header as string == Strings.AboutSponsorLink && Equals(m.Tag, AppLinks.Sponsor));
    }

    [Fact]
    public void AboutCommand_OpensTheDialog_AndIsInThePalette()
    {
        var dialogs = new MockDialogService();
        var vm = new MainWindowViewModel(new MockFileService(), dialogs, new MockRenderService(),
            new MockExportService(), new MockRecoveryStore(), new MockSessionStore(), new MockAppLog(), 0);

        vm.ShowAboutCommand.Execute(null);

        Assert.Equal(1, dialogs.ShowAboutCalled);
        Assert.Contains(vm.CommandPalette.FilteredCommands, c => c.Name == Strings.CommandAbout);
    }
}
