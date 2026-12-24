namespace Ascolotl.Tests.Unit.Export;

using Ascolotl.Export;

/// <summary>
/// End-to-end tests for <see cref="WebsiteExportService"/> against a real
/// temp folder — pages rendered, links rewritten, index generated.
/// </summary>
public class WebsiteExportServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _out;

    public WebsiteExportServiceTests()
    {
        _root = Directory.CreateTempSubdirectory("ascolotl-site-src-").FullName;
        _out = Directory.CreateTempSubdirectory("ascolotl-site-out-").FullName;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
        try { Directory.Delete(_out, recursive: true); } catch { }
    }

    [Fact]
    public async Task Export_RendersPages_RewritesLinks_GeneratesIndex()
    {
        File.WriteAllText(Path.Combine(_root, "readme.adoc"),
            "= Read Me\n\nSee link:docs/guide.adoc[the guide].\n");
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        File.WriteAllText(Path.Combine(_root, "docs", "guide.adoc"),
            "= User Guide\n\nContent.\n");

        var result = await new WebsiteExportService().ExportAsync(
            _root, ["readme.adoc", Path.Combine("docs", "guide.adoc")], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);

        var readme = File.ReadAllText(Path.Combine(_out, "readme.html"));
        Assert.Contains("docs/guide.html", readme);          // link rewritten
        Assert.DoesNotContain("guide.adoc", readme);
        Assert.True(File.Exists(Path.Combine(_out, "docs", "guide.html")));

        var index = File.ReadAllText(Path.Combine(_out, "index.html"));
        Assert.Contains("Read Me", index);
        Assert.Contains("User Guide", index);
    }

    [Fact]
    public async Task Export_IntoAFolderAboveTheProject_CopiesItsFiles()
    {
        var project = Directory.CreateDirectory(Path.Combine(_out, "manual")).FullName;
        Directory.CreateDirectory(Path.Combine(project, "img"));
        File.WriteAllBytes(Path.Combine(project, "img", "logo.png"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(project, "guide.adoc"), "= Guide\n\nimage::img/logo.png[]\n");

        var result = await new WebsiteExportService().ExportAsync(project, ["guide.adoc"], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(_out, "guide.html")));
        Assert.True(File.Exists(Path.Combine(_out, "img", "logo.png")));
    }

    [Fact]
    public async Task Export_IntoAFolderInsideTheProject_LeavesItsOwnPagesOut()
    {
        File.WriteAllText(Path.Combine(_root, "guide.adoc"), "= Guide\n");
        var site = Path.Combine(_root, "site");
        Directory.CreateDirectory(site);
        File.WriteAllText(Path.Combine(site, "old.html"), "");

        var result = await new WebsiteExportService().ExportAsync(_root, ["guide.adoc"], site, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(site, "site")));
    }

    [Fact]
    public async Task Export_DoesNotCopyWhatALinkPointsTo()
    {
        var secret = Path.Combine(_out, "..", $"secret-{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "private key");
        try
        {
            Directory.CreateDirectory(Path.Combine(_root, "img"));
            try { File.CreateSymbolicLink(Path.Combine(_root, "img", "logo.png"), secret); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // Windows without Developer Mode
            File.WriteAllText(Path.Combine(_root, "guide.adoc"), "= Guide\n\nimage::img/logo.png[]\n");

            var result = await new WebsiteExportService().ExportAsync(_root, ["guide.adoc"], _out, CancellationToken.None);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.False(File.Exists(Path.Combine(_out, "img", "logo.png")));
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public async Task Export_PageWithAnImageOnADevicePath_IsRefused()
    {
        File.WriteAllText(Path.Combine(_root, "guide.adoc"), "= Guide\n\nimage::/dev/zero[]\n");

        var result = await new WebsiteExportService().ExportAsync(_root, ["guide.adoc"], _out, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("/dev/zero", result.ErrorMessage);
    }

    [Fact]
    public async Task Export_ProjectWithOwnIndex_DoesNotClobberIt()
    {
        File.WriteAllText(Path.Combine(_root, "index.adoc"), "= My Own Index\n\nHome.\n");

        var result = await new WebsiteExportService().ExportAsync(
            _root, ["index.adoc"], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        var index = File.ReadAllText(Path.Combine(_out, "index.html"));
        Assert.Contains("My Own Index", index); // rendered doc, not generated listing
    }

    [Fact]
    public async Task Export_StaleHtmlInProject_DoesNotReplaceRenderedPage()
    {
        File.WriteAllText(Path.Combine(_root, "guide.adoc"), "= Guide\n\nFresh text.\n");
        File.WriteAllText(Path.Combine(_root, "guide.html"), "stale");

        var result = await new WebsiteExportService().ExportAsync(_root, ["guide.adoc"], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains("Fresh text.", File.ReadAllText(Path.Combine(_out, "guide.html")));
    }

    [Fact]
    public async Task Export_CopiesImages_SkipsDotFoldersAndOutput()
    {
        File.WriteAllText(Path.Combine(_root, "a.adoc"), "= A\n\nimage::images/logo.png[]\n");
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        File.WriteAllBytes(Path.Combine(_root, "images", "logo.png"), [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, ".git", "config"), "secret");
        var output = Path.Combine(_root, "site"); // output inside the project

        var result = await new WebsiteExportService().ExportAsync(_root, ["a.adoc"], output, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(output, "images", "logo.png")));
        Assert.False(Directory.Exists(Path.Combine(output, ".git")));
        Assert.False(Directory.Exists(Path.Combine(output, "site")));
        Assert.False(File.Exists(Path.Combine(output, "a.adoc")));
    }

    [Fact]
    public async Task Export_IncludeFromAnotherFolder_IsExpanded()
    {
        File.WriteAllText(Path.Combine(_root, "shared.adoc"), "Shared text.\n");
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        File.WriteAllText(Path.Combine(_root, "docs", "guide.adoc"), "= Guide\n\ninclude::../shared.adoc[]\n");

        var result = await new WebsiteExportService().ExportAsync(
            _root, [Path.Combine("docs", "guide.adoc")], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains("Shared text.", File.ReadAllText(Path.Combine(_out, "docs", "guide.html")));
    }

    [Fact]
    public async Task Export_TwoDocumentsWithSameOutputName_FailsWithoutWriting()
    {
        File.WriteAllText(Path.Combine(_root, "a.adoc"), "= From adoc\n");
        File.WriteAllText(Path.Combine(_root, "a.asciidoc"), "= From asciidoc\n");

        var result = await new WebsiteExportService().ExportAsync(
            _root, ["a.adoc", "a.asciidoc"], _out, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Contains("a.adoc and a.asciidoc", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(_out, "a.html")));
    }

    [Fact]
    public async Task Export_IndexUsesParsedTitle()
    {
        // A block comment before the title used to hide it from the index.
        File.WriteAllText(Path.Combine(_root, "a.adoc"), "////\nDraft notes\n////\n= Real Title\n\nText.\n");

        var result = await new WebsiteExportService().ExportAsync(_root, ["a.adoc"], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains(">Real Title</a>", File.ReadAllText(Path.Combine(_out, "index.html")));
    }

    [Fact]
    public async Task Export_EmptyProject_Fails()
    {
        var result = await new WebsiteExportService().ExportAsync(
            _root, [], _out, CancellationToken.None);
        Assert.False(result.IsSuccess);
    }

    /// <summary>Makes a folder link; false where this machine lets none be made.</summary>
    private static bool LinkFolder(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows()) return false;
            // Windows without Developer Mode: a junction needs no right.
            using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            made.WaitForExit();
            return made.ExitCode == 0;
        }
    }

    [Fact]
    public async Task Export_DocumentReachedThroughALink_IsLeftOut()
    {
        var outside = Directory.CreateTempSubdirectory("ascolotl-site-private-").FullName;
        var link = Path.Combine(_root, "linked");
        try
        {
            File.WriteAllText(Path.Combine(outside, "notes.adoc"), "= Private\n\nNot for the site.\n");
            File.WriteAllText(Path.Combine(_root, "own.adoc"), "= Own\n\nText.\n");
            if (!LinkFolder(link, outside)) return;

            var result = await new WebsiteExportService().ExportAsync(
                _root, ["own.adoc", Path.Combine("linked", "notes.adoc")], _out, CancellationToken.None);

            Assert.True(result.IsSuccess, result.ErrorMessage);
            Assert.True(File.Exists(Path.Combine(_out, "own.html")));
            Assert.False(File.Exists(Path.Combine(_out, "linked", "notes.html")));
            Assert.DoesNotContain("Private", File.ReadAllText(Path.Combine(_out, "index.html")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link); // the link, not what it leads to
            Directory.Delete(outside, recursive: true);
        }
    }

    [Fact]
    public async Task Export_DocumentInAnOlderEncoding_KeepsItsLetters()
    {
        File.WriteAllBytes(Path.Combine(_root, "old.adoc"), [.. "= Old\n\nCaf"u8, 0xE9, .. " d"u8, 0xE9, .. "j"u8, 0xE0, .. ".\n"u8]); // Windows-1252

        var result = await new WebsiteExportService().ExportAsync(_root, ["old.adoc"], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Contains("Café déjà.", File.ReadAllText(Path.Combine(_out, "old.html")));
    }

    [Fact]
    public async Task Export_CopiesOnlyTheFilesThePagesReferTo()
    {
        File.WriteAllText(Path.Combine(_root, "a.adoc"), "= A\n\nimage::images/logo.png[]\n\nlink:files/order%20form.xlsx[The form]\n");
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        File.WriteAllText(Path.Combine(_root, "docs", "b.md"), "# B\n\n![Logo](../images/mark.png)\n\n[Outside](../../outside.txt)\n");
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        File.WriteAllBytes(Path.Combine(_root, "images", "logo.png"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_root, "images", "mark.png"), [4, 5]);
        Directory.CreateDirectory(Path.Combine(_root, "files"));
        File.WriteAllBytes(Path.Combine(_root, "files", "order form.xlsx"), [6]);
        File.WriteAllText(Path.Combine(_root, "private.key"), "secret");
        File.WriteAllText(Path.Combine(_root, "appsettings.Production.json"), "{}");
        var outside = Path.Combine(_root, "..", "outside.txt");

        var result = await new WebsiteExportService().ExportAsync(_root, ["a.adoc", Path.Combine("docs", "b.md")], _out, CancellationToken.None);

        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(_out, "images", "logo.png")));
        Assert.Equal([4, 5], File.ReadAllBytes(Path.Combine(_out, "images", "mark.png")));
        Assert.True(File.Exists(Path.Combine(_out, "files", "order form.xlsx")));
        Assert.False(File.Exists(Path.Combine(_out, "private.key")));
        Assert.False(File.Exists(Path.Combine(_out, "appsettings.Production.json")));
        Assert.False(File.Exists(Path.Combine(_out, "..", "outside.txt")), outside);
    }
}
