namespace Ascolotl.Tests.Unit.Services;

using Ascolotl.Core.Services;

public sealed class LocalIncludeReaderTests
{
    [Theory]
    [InlineData(@"\\attacker\share\x.adoc", true)]
    [InlineData("//attacker/share/x.adoc", true)]
    [InlineData(@"\\?\C:\docs\x.adoc", true)]
    [InlineData(@"\\.\PhysicalDrive0", true)]
    [InlineData("/dev/zero", true)]
    [InlineData("/proc/self/environ", true)]
    [InlineData(@"\??\UNC\attacker\share\x.yml", true)]
    [InlineData(@"\??\GLOBALROOT\Device\Mup\attacker\share\x.yml", true)]
    [InlineData(@"\\corp\docs\shared\x.adoc", false)] // same server as the document
    [InlineData(@"C:\docs\x.adoc", false)]
    [InlineData("/home/me/shared.adoc", false)]
    public void IsBlocked(string path, bool blocked)
        => Assert.Equal(blocked, LocalIncludeReader.IsBlocked(path, @"\\corp\docs\guide"));

    [Fact]
    public void IsBlocked_DotDotIntoDevices_OnUnix()
    {
        if (OperatingSystem.IsWindows())
            return; // /dev is an ordinary folder name there
        Assert.True(LocalIncludeReader.IsBlocked("/home/u/docs/../../../dev/zero", "/home/u/docs"));
    }

    [Fact]
    public void IncludeRoot_IsTheOpenFolder_ElseTheRepository_ElseTheDocumentFolder()
    {
        var top = Directory.CreateTempSubdirectory("ascolotl-root-").FullName;
        try
        {
            var docs = Directory.CreateDirectory(Path.Combine(top, "repo", "docs")).FullName;
            Assert.Equal(docs, LocalIncludeReader.IncludeRoot(docs, null));
            Directory.CreateDirectory(Path.Combine(top, "repo", ".git"));
            Assert.Equal(Path.Combine(top, "repo"), LocalIncludeReader.IncludeRoot(docs, null));
            Assert.Equal(top, LocalIncludeReader.IncludeRoot(docs, top));
            Assert.Equal(Path.Combine(top, "repo"), LocalIncludeReader.IncludeRoot(docs, Path.GetTempPath() + "elsewhere"));
            Assert.Null(LocalIncludeReader.IncludeRoot(null, top)); // unsaved: the user's own typing
        }
        finally
        {
            Directory.Delete(top, recursive: true);
        }
    }

    [Fact]
    public void IncludesLeavingTheRepository_AreNotRead_EvenThroughALink()
    {
        var top = Directory.CreateTempSubdirectory("ascolotl-root-").FullName;
        try
        {
            var repo = Directory.CreateDirectory(Path.Combine(top, "repo")).FullName;
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            File.WriteAllText(Path.Combine(top, "secret.txt"), "SECRET");
            File.WriteAllText(Path.Combine(repo, "shared.adoc"), "SHARED");
            var source = $"= Doc\n\ninclude::shared.adoc[]\n\ninclude::../secret.txt[]\n\ninclude::{Path.Combine(top, "secret.txt")}[]\n";
            try
            {
                File.CreateSymbolicLink(Path.Combine(repo, "link.txt"), Path.Combine(top, "secret.txt"));
                source += "\ninclude::link.txt[]\n";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // Windows without Developer Mode

            var parsed = DocumentParser.Parse(source, false, repo);
            using var output = new MemoryStream();
            new AdocNet.Converters.Html.HtmlRenderer().Render(parsed.Document, output, new AdocNet.Converters.Html.HtmlRenderOptions());
            var text = System.Text.Encoding.UTF8.GetString(output.ToArray());

            Assert.Contains("SHARED", text);
            Assert.DoesNotContain("SECRET", text);
            Assert.Contains(parsed.Diagnostics, d => d.Message.Contains("outside the project"));
        }
        finally
        {
            Directory.Delete(top, recursive: true);
        }
    }

    /// <summary>Two links each inside the repository, or a link then "..", still lead out of it.</summary>
    [Fact]
    public void IncludesThroughChainedLinksOrDotDot_AreNotRead()
    {
        var top = Directory.CreateTempSubdirectory("ascolotl-chain-").FullName;
        try
        {
            var repo = Directory.CreateDirectory(Path.Combine(top, "repo")).FullName;
            Directory.CreateDirectory(Path.Combine(repo, ".git"));
            var secret = Directory.CreateDirectory(Path.Combine(top, "secret", "deeper")).FullName;
            File.WriteAllText(Path.Combine(top, "secret", "s.txt"), "SECRET");
            File.WriteAllText(Path.Combine(repo, "own.txt"), "OWN");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(repo, "d"), "..");          // repo/d: the folder above
                Directory.CreateSymbolicLink(Path.Combine(repo, "k"), "d/secret");    // inside, by its name
                Directory.CreateSymbolicLink(Path.Combine(repo, "m"), secret);        // its parent holds s.txt
                Directory.CreateSymbolicLink(Path.Combine(repo, "same"), ".");        // a link that stays inside
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // Windows without Developer Mode

            var parsed = DocumentParser.Parse("= Doc\n\ninclude::k/s.txt[]\n\ninclude::m/../s.txt[]\n\ninclude::same/own.txt[]\n", false, repo);
            using var output = new MemoryStream();
            new AdocNet.Converters.Html.HtmlRenderer().Render(parsed.Document, output, new AdocNet.Converters.Html.HtmlRenderOptions());
            var text = System.Text.Encoding.UTF8.GetString(output.ToArray());

            Assert.DoesNotContain("SECRET", text);
            Assert.Contains("OWN", text);
        }
        finally
        {
            Directory.Delete(top, recursive: true);
        }
    }

    /// <summary>Folders resolved once for a parse lead where the whole walk does, links and ".." included.</summary>
    [Fact]
    public void RealPath_FromKnownFolders_IsTheWholeWalk()
    {
        var top = Directory.CreateTempSubdirectory("ascolotl-folders-").FullName;
        try
        {
            var repo = Directory.CreateDirectory(Path.Combine(top, "repo")).FullName;
            Directory.CreateDirectory(Path.Combine(top, "secret", "deeper"));
            File.WriteAllText(Path.Combine(top, "secret", "s.txt"), "SECRET");
            File.WriteAllText(Path.Combine(repo, "own.txt"), "OWN");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(repo, "d"), "..");
                Directory.CreateSymbolicLink(Path.Combine(repo, "k"), "d/secret");
                Directory.CreateSymbolicLink(Path.Combine(repo, "m"), Path.Combine(top, "secret", "deeper"));
                File.CreateSymbolicLink(Path.Combine(repo, "f.txt"), Path.Combine("k", "s.txt"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // Windows without Developer Mode

            var folders = new Dictionary<string, string>();
            string[] names = ["own.txt", "k/s.txt", "m/../s.txt", "d/secret/s.txt", "f.txt", "k/missing/x.txt", "k", "m/..", "./k/./s.txt"];
            foreach (var pass in new[] { 1, 2 }) // the second pass finds every folder already known
                foreach (var name in names)
                {
                    var path = Path.Combine(repo, name);
                    Assert.Equal(LocalIncludeReader.RealPath(path), LocalIncludeReader.RealPath(path, folders));
                }
            Assert.NotEmpty(folders);
        }
        finally
        {
            Directory.Delete(top, recursive: true);
        }
    }

    [Fact]
    public async Task IncludesThatMultiply_StopAtTheBudget_AndSaySo()
    {
        // f0 includes f1 four times, f1 includes f2 four times...: f9 alone is read 4^9 times unchecked.
        var dir = Directory.CreateTempSubdirectory("ascolotl-fanout-").FullName;
        try
        {
            for (var i = 0; i < 10; i++)
                File.WriteAllText(Path.Combine(dir, $"f{i}.adoc"),
                    i == 9 ? "leaf\n" : string.Concat(Enumerable.Repeat($"include::f{i + 1}.adoc[]\n\n", 4)));

            var result = await new AdocRenderService().RenderAsync(
                "= Doc\n\ninclude::f0.adoc[]\n", dir, markdown: false, standalone: false, CancellationToken.None);

            var leaves = result.LineOrigins!.Count(o => Path.GetFileName(o.SourceFile) == "f9.adoc");
            Assert.InRange(leaves, 1, LocalIncludeReader.MaxReads);
            Assert.Contains(result.Diagnostics!, d => d.Message.Contains($"more than {LocalIncludeReader.MaxReads} files"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Preview_NetworkInclude_IsNotReadAndIsReported()
    {
        if (!OperatingSystem.IsWindows())
            return; // \\server\share is a file name elsewhere
        var result = await new AdocRenderService().RenderAsync(
            "= Doc\n\ninclude::\\\\attacker\\share\\x.adoc[]\n", Path.GetTempPath(), markdown: false, standalone: false, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Contains(result.Diagnostics!, d => d.Message.Contains("network and device paths are not read"));
    }

    [Fact]
    public void Read_AFileInAnOlderEncoding_KeepsItsLetters()
    {
        var folder = Directory.CreateTempSubdirectory("ascolotl-incl-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "part.adoc"), [.. "Caf"u8, 0xE9, .. ".\n"u8]); // Windows-1252

            var parsed = DocumentParser.Parse("= T\n\ninclude::part.adoc[]\n", false, folder);

            using var output = new MemoryStream();
            new AdocNet.Converters.Html.HtmlRenderer().Render(parsed.Document, output, new AdocNet.Converters.Html.HtmlRenderOptions());

            Assert.Contains("Café.", System.Text.Encoding.UTF8.GetString(output.ToArray()));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
