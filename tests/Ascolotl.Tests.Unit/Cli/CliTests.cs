using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ascolotl.Core.Models;

public sealed class CliTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ascolotl-cli-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }

    private string Document()
    {
        var path = Path.Combine(_folder, "guide.adoc");
        File.WriteAllText(path, "= Guide\n\nSome *text*.\n");
        return path;
    }

    private string WarningDocument()
    {
        var path = Path.Combine(_folder, "anchors.adoc");
        File.WriteAllText(path, "= Anchors\n\n[[same]]\nOne.\n\n[[same]]\nTwo.\n");
        return path;
    }

    private static (int Code, string Out, string Error) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = Cli.Run(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("pdf", "pdf")]
    [InlineData("pdf-landscape", "pdf")]
    [InlineData("html", "html")]
    [InlineData("epub", "epub")]
    [InlineData("docbook", "xml")]
    [InlineData("docx", "docx")]
    public void Export_EveryFormat_WritesTheFile(string format, string extension)
    {
        var input = Document();
        var output = Path.Combine(_folder, "out", "guide." + extension);

        Assert.Equal(0, Cli.Run(["export", input, "--format", format, "--out", output]));
        var written = new FileInfo(output);
        Assert.True(written.Exists);
        Assert.True(written.Length > 0);
    }

    [Fact]
    public void Import_APdf_WritesTheAsciiDoc()
    {
        var pdf = Path.Combine(_folder, "guide.pdf");
        Assert.Equal(0, Cli.Run(["export", Document(), "--out", pdf]));
        var adoc = Path.Combine(_folder, "back", "guide.adoc");

        var (code, output, _) = Run("import", pdf, "--out", adoc);

        Assert.Equal(0, code);
        Assert.Contains(adoc, output);
        Assert.Contains("Some", File.ReadAllText(adoc));
    }

    [Fact]
    public void Import_WithNoOut_WritesBeside_AndItsImagesInAFolderOfTheirs()
    {
        var html = Path.Combine(_folder, "page.html");
        File.WriteAllText(html, "<html><body><h1>Page</h1><img src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==\"></body></html>");

        var (code, output, _) = Run("import", html, "--json");

        Assert.Equal(0, code);
        var adoc = Path.Combine(_folder, "page.adoc");
        using var json = JsonDocument.Parse(output);
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(adoc, json.RootElement.GetProperty("output").GetString());
        Assert.Contains("image::page-media/", File.ReadAllText(adoc));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "page-media")));
    }

    [Theory]
    [InlineData("notes.txt", "Hello\n", "= notes")]
    [InlineData("notes.md", "# Notes\n\nSome *text*.\n", "= Notes")]
    public void Import_TextAndMarkdown_Convert(string name, string content, string title)
    {
        var input = Path.Combine(_folder, name);
        File.WriteAllText(input, content);

        Assert.Equal(0, Cli.Run(["import", input]));
        Assert.StartsWith(title, File.ReadAllText(Path.Combine(_folder, "notes.adoc")));
    }

    [Fact]
    public void Import_OverAnExistingFile_IsRefused_AndKeepsIt()
    {
        var adoc = Document(); // guide.adoc, the source of the guide.html beside it
        File.WriteAllText(Path.Combine(_folder, "guide.html"), "<html><body><p>Other</p></body></html>");

        var (code, _, error) = Run("import", Path.Combine(_folder, "guide.html"));

        Assert.Equal(2, code);
        Assert.Contains(adoc, error);
        Assert.Equal("= Guide\n\nSome *text*.\n", File.ReadAllText(adoc));
    }

    [Fact]
    public void Import_AFileItCannotConvert_SaysSo()
    {
        var input = Path.Combine(_folder, "data.xyz");
        File.WriteAllText(input, "x");

        var (code, _, error) = Run("import", input);

        Assert.Equal(2, code);
        Assert.Contains("data.xyz", error);
        Assert.False(File.Exists(Path.Combine(_folder, "data.adoc")));
    }

    [Theory]
    [InlineData("import", "-o")]
    [InlineData("export", "--out")]
    [InlineData("export", "--format")]
    [InlineData("export", "--project")]
    [InlineData("export", "--port")]
    public void AnOptionWithNothingAfterIt_SaysWhatIsMissing(string command, string option)
    {
        var (code, _, error) = Run(command, Document(), option);

        Assert.Equal(2, code);
        Assert.Contains($"{option} needs a value", error);
    }

    [Fact]
    public void Export_WithNoOut_WritesBesideTheDocument()
    {
        var input = Document();

        Assert.Equal(0, Cli.Run(["export", input, "--format", "html"]));
        Assert.True(File.Exists(Path.Combine(_folder, "guide.html")));
    }

    [Fact]
    public void Export_WithABareOutName_WritesInTheCurrentFolder()
    {
        var input = Document();
        var name = $"ascolotl-cli-{Guid.NewGuid():N}.html";
        var expected = Path.Combine(Directory.GetCurrentDirectory(), name);
        try
        {
            Assert.Equal(0, Cli.Run(["export", input, "--format", "html", "--out", name]));
            Assert.True(File.Exists(expected));
        }
        finally
        {
            File.Delete(expected);
        }
    }

    [Fact]
    public void Export_AMissingFile_SaysSoAndExitsTwo()
    {
        var run = Run("export", Path.Combine(_folder, "gone.adoc"), "--format", "html");

        Assert.Equal(2, run.Code);
        Assert.Contains("File not found", run.Error);
    }

    [Fact]
    public void Check_AMissingFile_SaysSoAndExitsTwo()
    {
        var run = Run("check", Path.Combine(_folder, "gone.adoc"));

        Assert.Equal(2, run.Code);
        Assert.Contains("Not found", run.Error);
    }

    [Fact]
    public void Check_AFolder_ChecksTheDocumentsInItsSubfoldersToo()
    {
        Document();
        WarningDocument();
        var nested = Directory.CreateDirectory(Path.Combine(_folder, "chapters")).FullName;
        File.WriteAllText(Path.Combine(nested, "extra.adoc"), "= Extra\n");

        var run = Run("check", _folder, "--json");

        Assert.Equal(0, run.Code);
        using var json = JsonDocument.Parse(run.Out);
        Assert.True(json.RootElement.GetProperty("problems").GetInt32() > 0);
    }

    [Fact]
    public void Export_AFileAnotherProgramHoldsOpen_SaysSoAndExitsOne()
    {
        if (!OperatingSystem.IsWindows()) return; // only Windows refuses to read a file held open exclusively
        var input = Document();
        using var held = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(1, Cli.Run(["export", input, "--format", "html", "--out", Path.Combine(_folder, "out.html")]));
    }

    [Fact]
    public void Export_WithProject_ReachesIncludesOutsideTheDocumentFolder()
    {
        var chapter = Path.Combine(_folder, "chapter");
        var shared = Path.Combine(_folder, "shared");
        Directory.CreateDirectory(chapter);
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "part.adoc"), "Shared text.\n");
        var input = Path.Combine(chapter, "guide.adoc");
        File.WriteAllText(input, "= Guide\n\ninclude::../shared/part.adoc[]\n");
        var with = Path.Combine(_folder, "with.html");
        var without = Path.Combine(_folder, "without.html");

        Assert.Equal(0, Run("export", input, "--format", "html", "--out", without).Code);
        Assert.Equal(0, Run("export", input, "--format", "html", "--out", with, "--project", _folder).Code);
        Assert.Contains("Shared text.", File.ReadAllText(with));
        Assert.DoesNotContain("Shared text.", File.ReadAllText(without));
    }

    [Fact]
    public void Quiet_PrintsNothingButErrors()
    {
        var output = Path.Combine(_folder, "quiet.html");

        var run = Run("export", Document(), "--format", "html", "--out", output, "--quiet");

        Assert.Equal(0, run.Code);
        Assert.Equal("", run.Out);
        Assert.Equal("", run.Error);
    }

    [Fact]
    public void Export_Json_SaysWhereTheFileWent()
    {
        var output = Path.Combine(_folder, "json.html");

        var run = Run("export", Document(), "--format", "html", "--out", output, "--json");

        Assert.Equal(0, run.Code);
        using var json = JsonDocument.Parse(run.Out);
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(output, json.RootElement.GetProperty("output").GetString());
    }

    [Fact]
    public void Version_SaysTheVersion()
    {
        var run = Run("--version");

        Assert.Equal(0, run.Code);
        Assert.StartsWith("ascolotl ", run.Out);
    }

    [Fact]
    public void Check_AWarning_ExitsZeroUnlessStrict()
    {
        var input = WarningDocument();

        Assert.Equal(0, Run("check", input).Code);
        var strict = Run("check", input, "--strict");
        Assert.Equal(1, strict.Code);
        Assert.Contains(": Warning: ", strict.Out);
    }

    [Fact]
    public void Check_AProblemInsideAnInclude_NamesThatFileAndLine()
    {
        var chapter = Path.Combine(_folder, "chapter.adoc");
        File.WriteAllText(chapter, "See <<nowhere>>.\n");
        var input = Path.Combine(_folder, "book.adoc");
        File.WriteAllText(input, "= Book\n\ninclude::chapter.adoc[]\n");

        var run = Run("check", input);

        Assert.Equal(0, run.Code);
        Assert.Contains(chapter + ":1: Warning: Cross-reference not found: nowhere", run.Out);
    }

    [Fact]
    public void Check_Json_ReportsOneObject()
    {
        var run = Run("check", WarningDocument(), "--json");

        Assert.Equal(0, run.Code);
        using var json = JsonDocument.Parse(run.Out);
        Assert.True(json.RootElement.GetProperty("problems").GetInt32() > 0);
        Assert.Equal(0, json.RootElement.GetProperty("errors").GetInt32());
        Assert.Equal("Warning", json.RootElement.GetProperty("diagnostics")[0].GetProperty("severity").GetString());
    }

    [Fact]
    public async Task Watch_ExportsAgainAfterAChange()
    {
        var input = Document();
        var page = Path.Combine(_folder, "watch.html");
        var text = new StringWriter();
        using var stop = new CancellationTokenSource();
        var watch = Task.Run(() => Cli.WatchUntil(
            new Job(input, page, ExportFormat.Html, Theme: null), new Options(text, text), stop.Token));

        Assert.Contains("Some", await PageWith("Some"));

        File.WriteAllText(input, "= Guide\n\nChanged text.\n");
        var changed = await PageWith("Changed text.");

        stop.Cancel();
        await watch;

        Assert.True(changed.Contains("Changed text."), "The page was not exported again: " + text);

        async Task<string> PageWith(string words)
        {
            var html = "";
            for (var i = 0; i < 200 && !html.Contains(words); i++)
            {
                await Task.Delay(50);
                try { html = File.ReadAllText(page); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // not there yet, or being replaced
            }
            return html;
        }
    }

    /// <summary>
    /// What <c>serve</c> answers to each request in turn, each given as its path and its Host header,
    /// where {0} stands for the server's port.
    /// </summary>
    private static async Task<string[]> Serve(string input, params (string Path, string? Host)[] requests)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var text = new StringWriter();
        using var stop = new CancellationTokenSource();
        var serve = Task.Run(() => Cli.ServeUntil(input, new Options(text, text), listener, stop.Token));

        var answers = new List<string>();
        foreach (var (path, host) in requests)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            using var stream = client.GetStream();
            using (var writer = new StreamWriter(stream, Encoding.ASCII, 1024, leaveOpen: true) { NewLine = "\r\n" })
            {
                await writer.WriteLineAsync($"GET {path} HTTP/1.1");
                if (host is not null) await writer.WriteLineAsync("Host: " + string.Format(host, port));
                await writer.WriteLineAsync();
                await writer.FlushAsync();
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            answers.Add(await reader.ReadToEndAsync());
        }

        stop.Cancel();
        await serve;
        return [.. answers];
    }

    [Fact]
    public async Task Serve_AnswersWithTheDocumentAsHtml()
    {
        var answer = (await Serve(Document(), ("/", "127.0.0.1:{0}")))[0];

        Assert.Contains("HTTP/1.1 200 OK", answer);
        Assert.Contains("Guide", answer);
    }

    [Fact]
    public async Task Serve_ARequestForAnotherSitesName_IsRefused()
    {
        var answers = await Serve(Document(), ("/", "evil.example:{0}"), ("/", null), ("/", "LocalHost:{0}"));

        Assert.StartsWith("HTTP/1.1 403 Forbidden", answers[0]); // a site that points its name at 127.0.0.1
        Assert.StartsWith("HTTP/1.1 403 Forbidden", answers[1]);
        Assert.DoesNotContain("Guide", answers[0] + answers[1]);
        Assert.StartsWith("HTTP/1.1 200 OK", answers[2]);
    }

    [Fact]
    public async Task Serve_AnotherPath_AnswersWithThatFileOfTheFolderNotThePage()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "book")).FullName;
        var input = Path.Combine(folder, "guide.adoc");
        File.WriteAllText(input, "= Guide\n\nimage::logo.png[]\n");
        File.WriteAllText(Path.Combine(folder, "logo.png"), "the logo");
        File.WriteAllText(Path.Combine(_folder, "secret.png"), "the secret");
        File.WriteAllText(Path.Combine(folder, ".env"), "the token");
        File.WriteAllText(Path.Combine(folder, ".hidden.png"), "the token");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, ".git")).FullName, "x.png"), "the token");
        const string host = "127.0.0.1:{0}";

        var answers = await Serve(input, ("/logo.png?v=2", host), ("/missing.png", host),
            ("/%2e%2e/secret.png", host), ("/../secret.png", host), ("/C:/Windows/win.ini", host), ("/%00", host),
            ("/guide.adoc", host), ("/.env", host), ("/.hidden.png", host), ("/.git/x.png", host)); // a page's script must not read them

        Assert.StartsWith("HTTP/1.1 200 OK", answers[0]);
        Assert.Contains("Content-Type: image/png", answers[0]);
        Assert.EndsWith("the logo", answers[0]);
        Assert.All(answers[1..], answer => Assert.StartsWith("HTTP/1.1 404 Not Found", answer));
        Assert.All(answers, answer => Assert.DoesNotContain("Guide", answer));
    }

    [Fact]
    public async Task Serve_AFileReachedThroughALink_IsNotServed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "book")).FullName;
        var input = Path.Combine(folder, "guide.adoc");
        File.WriteAllText(input, "= Guide\n");
        File.WriteAllText(Path.Combine(_folder, "secret.png"), "the secret");
        try { Directory.CreateSymbolicLink(Path.Combine(folder, "shared"), _folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; } // Windows without the right to make links

        var answer = (await Serve(input, ("/shared/secret.png", "127.0.0.1:{0}")))[0];

        Assert.StartsWith("HTTP/1.1 404 Not Found", answer); // a cloned repository's link may lead anywhere
    }

    [Theory]
    [InlineData("70000")]
    [InlineData("abc")]
    [InlineData("-1")]
    public void Serve_NotAPort_SaysSoAndExitsTwo(string port)
    {
        var run = Run("serve", Document(), "--port", port);

        Assert.Equal(2, run.Code);
        Assert.Contains($"Not a port: {port}", run.Error);
    }

    [Theory]
    [InlineData("guide.html", "html", null)]
    [InlineData("guide.pdf", "pdf", null)]
    [InlineData("guide.adoc", "html", "guide.adoc")]
    public void Export_OntoTheDocumentItReads_IsRefused(string name, string format, string? outName)
    {
        var input = Path.Combine(_folder, name);
        File.WriteAllText(input, "Mine.\n");
        string[] args = outName is null ? ["export", input, "--format", format] : ["export", input, "--format", format, "--out", Path.Combine(_folder, ".", outName)];

        var (code, _, error) = Run(args);

        Assert.Equal(2, code);
        Assert.Contains("would write over the document itself", error);
        Assert.Equal("Mine.\n", File.ReadAllText(input));
    }
}
