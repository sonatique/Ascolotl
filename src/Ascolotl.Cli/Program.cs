using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ascolotl.Core.Editing;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;
using Ascolotl.Export;

return Cli.Run(args);

internal static class Cli
{
    private static readonly string Version = typeof(Cli).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public static int Run(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var options = new Options(output, error);
        var rest = Options.Take(args, options);
        if (rest is [.., "--project" or "--port"]) return options.Fail($"{rest[^1]} needs a value."); // given last, so Take left it

        if (options.ShowVersion)
        {
            output.WriteLine($"ascolotl {Version}");
            return 0;
        }
        if (rest.Length == 0 || rest[0] is "-h" or "--help" or "help" || rest.Contains("--help"))
        {
            Usage(output);
            return 0;
        }

        return rest[0] switch
        {
            "export" => Export(rest[1..], options),
            "check" => Check(rest[1..], options),
            "import" => Import(rest[1..], options),
            "watch" => Watch(rest[1..], options),
            "serve" => Serve(rest[1..], options),
            _ => Unknown(rest[0], options),
        };
    }

    private static int Export(string[] args, Options options)
    {
        if (ReadJob(args, options, "export", out var exit) is not { } job) return exit;

        var (ok, message, warnings) = Build(job, options);
        foreach (var warning in warnings) options.Error.WriteLine("warning: " + warning);
        if (!ok) return Failed(options, message);

        if (options.Json)
            options.Output.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                format = job.Format.DisplayName(),
                output = job.Output,
            }));
        else
            options.Say($"{job.Format.DisplayName()}: {job.Output}");
        return 0;
    }

    private static int Import(string[] args, Options options)
    {
        string? input = null;
        string? output = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] is "--out" or "-o" && i + 1 < args.Length) output = args[++i];
            else if (args[i] is "--out" or "-o") return options.Fail($"{args[i]} needs a value.");
            else if (args[i].StartsWith('-')) return options.Fail($"Unknown option: {args[i]}");
            else input ??= args[i];
        }
        if (input is null) return options.Fail("import needs a file.");
        if (!File.Exists(input)) return options.Fail($"File not found: {input}");
        if (ImportFormatExtensions.Of(input) is not { } format)
            return options.Fail($"Cannot import {input}: give a Word, Markdown, HTML, PDF or text file.");

        output ??= Path.ChangeExtension(input, ".adoc");
        var media = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, Path.GetFileNameWithoutExtension(output) + "-media");
        // Often the document that was exported to this file: never written over.
        if (File.Exists(output)) return options.Fail($"Already there: {output}. Give another --out.");
        if (format != ImportFormat.PlainText && Directory.Exists(media)) return options.Fail($"Already there: {media}. Give another --out.");

        ImportOutcome outcome;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            if (format == ImportFormat.PlainText)
            {
                File.WriteAllText(output, PlainTextImport.ToAsciiDoc(TextFile.Read(input).Text, Path.GetFileNameWithoutExtension(input)), TextFile.Utf8NoBom);
                outcome = new ImportOutcome { IsSuccess = true, OutputPath = output };
            }
            else
                outcome = new DocumentImportService().ImportAsync(format, input, output, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(options, $"{input}: {ex.Message}");
        }
        if (!outcome.IsSuccess) return Failed(options, ImportSummary.Describe(outcome));

        foreach (var issue in outcome.Issues) options.Error.WriteLine(issue); // each says its kind: "Warning: …"
        if (options.Json)
            options.Output.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                format = format.DisplayName(),
                output,
                fidelity = outcome.Fidelity,
                images = outcome.Images,
                tables = outcome.Tables,
            }));
        else
            options.Say($"{format.DisplayName()} to AsciiDoc: {output}");
        return 0;
    }

    private static int Check(string[] args, Options options)
    {
        var path = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (path is null) return options.Fail("check needs a file or folder.");
        if (!File.Exists(path) && !Directory.Exists(path)) return options.Fail($"Not found: {path}");

        var files = File.Exists(path) ? [path] : FolderSearch.Documents(path).ToList();
        var rows = new List<object>();
        var problems = 0;
        var errors = 0;
        foreach (var file in files)
        {
            try
            {
                var source = TextFile.Read(file).Text;
                var markdown = MarkdownFile.Is(file);
                var basePath = Path.GetDirectoryName(Path.GetFullPath(file));
                var parsed = DocumentParser.Parse(source, markdown, basePath, projectFolder: options.Project);
                var diagnostics = DiagnosticMapper.Map(parsed.Diagnostics);
                diagnostics.AddRange(DocumentLinter.Lint(parsed, markdown, basePath, source));
                foreach (var diagnostic in diagnostics)
                {
                    problems++;
                    if (diagnostic.Severity == DiagnosticSeverity.Error) errors++;
                    if (options.Json)
                        rows.Add(new
                        {
                            file,
                            line = diagnostic.IsUnanchored ? (int?)null : diagnostic.Line + 1,
                            sourceFile = diagnostic.SourceFile,
                            sourceFileLine = diagnostic.SourceFile is null ? (int?)null : diagnostic.SourceFileLine,
                            severity = diagnostic.Severity.ToString(),
                            message = diagnostic.Message,
                        });
                    else if (!options.Quiet)
                    {
                        var where = !diagnostic.IsUnanchored
                            ? $"{file}:{diagnostic.Line + 1}"
                            : diagnostic.SourceFile is { } included
                                ? $"{Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".", included)}:{diagnostic.SourceFileLine}"
                                : file;
                        options.Output.WriteLine($"{where}: {diagnostic.Severity}: {diagnostic.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                // A file that cannot be read or parsed stops that file, not the run.
                options.Error.WriteLine($"{file}: {ex.Message}");
                errors++;
            }
        }

        if (options.Json)
            options.Output.WriteLine(JsonSerializer.Serialize(new
            {
                documents = files.Count,
                problems,
                errors,
                diagnostics = rows,
            }));
        else
            options.Say($"{problems} problem(s) in {files.Count} document(s).");

        return errors > 0 || (options.Strict && problems > 0) ? 1 : 0;
    }

    private static int Watch(string[] args, Options options)
    {
        if (ReadJob(args, options, "watch", out var exit) is not { } job) return exit;

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        options.Say($"Watching {job.Input}. Press Ctrl+C to stop.");
        return WatchUntil(job, options, stop.Token);
    }

    internal static int WatchUntil(Job job, Options options, CancellationToken stop)
    {
        using var watcher = new FileSystemWatcher(
            Path.GetDirectoryName(Path.GetFullPath(job.Input)) ?? ".", Path.GetFileName(job.Input))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        using var changed = new AutoResetEvent(false);
        watcher.Changed += (_, _) => changed.Set();
        watcher.Created += (_, _) => changed.Set();
        watcher.Renamed += (_, _) => changed.Set();
        watcher.EnableRaisingEvents = true;
        WriteOnce(job, options); // watched already: a save while it writes is not missed

        while (!stop.IsCancellationRequested)
        {
            if (!changed.WaitOne(200)) continue;
            while (changed.WaitOne(200)) { } // an editor's save is several writes: wait for the last
            WriteOnce(job, options);
        }
        return 0;
    }

    private static void WriteOnce(Job job, Options options)
    {
        var (ok, message, warnings) = Build(job, options);
        foreach (var warning in warnings) options.Error.WriteLine("warning: " + warning);
        if (!ok)
        {
            options.Error.WriteLine(message); // a half-written file fails once; the watch goes on
            return;
        }
        options.Say($"{job.Format.DisplayName()}: {job.Output}");
    }

    private static int Serve(string[] args, Options options)
    {
        var input = args.FirstOrDefault(a => !a.StartsWith('-'));
        if (input is null) return options.Fail("serve needs a document.");
        if (!File.Exists(input)) return options.Fail($"File not found: {input}");
        if (!int.TryParse(options.Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port > IPEndPoint.MaxPort)
            return options.Fail($"Not a port: {options.Port}");

        var listener = new TcpListener(IPAddress.Loopback, port);
        try { listener.Start(); }
        catch (SocketException ex) { return options.Fail($"Cannot listen on port {port}: {ex.Message}"); }

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        options.Say($"Serving {input} at http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/. Press Ctrl+C to stop.");
        return ServeUntil(input, options, listener, stop.Token);
    }

    internal static int ServeUntil(string input, Options options, TcpListener listener, CancellationToken stop)
    {
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cancel = stop.Register(listener.Stop); // ends the wait below
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch (Exception) when (stop.IsCancellationRequested) { break; }
            try { using (client) Answer(client, input, options, port); }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or UnauthorizedAccessException)
            {
                // The browser hung up, or a file could not be read: one page must not stop the server.
            }
        }
        listener.Stop();
        return 0;
    }

    private static void Answer(TcpClient client, string input, Options options, int port)
    {
        client.ReceiveTimeout = client.SendTimeout = 2000; // a socket that never speaks (a browser's preconnect) must not hold up every page
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
        var request = reader.ReadLine() ?? "";
        string? host = null;
        while (reader.ReadLine() is { Length: > 0 } header)
            if (header.StartsWith("Host:", StringComparison.OrdinalIgnoreCase)) host = header[5..].Trim();

        var target = request.Split(' ') is [_, var path, ..] ? path.Split('?', '#')[0] : "/";

        var (status, type, body) = !IsOwnHost(host, port) ? Text("403 Forbidden")
            : target == "/" ? Page(input, options)
            : FileUnder(Path.GetDirectoryName(Path.GetFullPath(input))!, target) is { } file ? ("200 OK", ContentType(file)!, File.ReadAllBytes(file))
            : Text("404 Not Found");
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true) { NewLine = "\r\n" };
        writer.WriteLine("HTTP/1.1 " + status);
        writer.WriteLine("Content-Type: " + type);
        writer.WriteLine($"Content-Length: {body.Length}");
        writer.WriteLine("Connection: close");
        writer.WriteLine();
        writer.Flush();
        if (!request.StartsWith("HEAD ")) stream.Write(body);
    }

    /// <summary>
    /// Whether the request names this server the way this machine's browser does: a site that points
    /// its own name at 127.0.0.1 (DNS rebinding) must not read the page.
    /// </summary>
    private static bool IsOwnHost(string? host, int port)
    {
        if (host is not null && !host.Contains(':')) host += ":80"; // a browser leaves the default port out
        return string.Equals(host, $"127.0.0.1:{port}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, $"localhost:{port}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The image or style sheet of the document's folder a page asks for; null for any other file, and
    /// for one that is not there, outside the folder, hidden, or reached through a link, which may lead out of it.
    /// </summary>
    private static string? FileUnder(string folder, string target)
    {
        var path = Path.Combine(folder, Uri.UnescapeDataString(target).TrimStart('/'));
        if (LocalIncludeReader.IsBlocked(path, folder)) return null; // another computer, a device, or no path at all
        path = Path.GetFullPath(path);
        var prefix = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, FilePaths.Comparison) || ContentType(path) is null || !File.Exists(path)) return null;
        // A script in the page runs on this server: .git, .env and the sources are not for it to read.
        if (path[prefix.Length..].Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.'))) return null;
        for (var name = path; name.Length > prefix.Length; name = Path.GetDirectoryName(name)!)
            if (new FileInfo(name).LinkTarget is not null) return null;
        return path;
    }

    private static string? ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        ".css" => "text/css",
        _ => null,
    };

    private static (string Status, string Type, byte[] Body) Text(string status) =>
        (status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(status));

    private static (string Status, string Type, byte[] Body) Page(string input, Options options)
    {
        // The user's own folder: on Linux /tmp would let another user read the page while it is there.
        var path = Path.Combine(Directory.CreateDirectory(PrintFiles.TempFolder).FullName, $"serve-{Guid.NewGuid():N}.html");
        var (ok, message, _) = Build(new Job(input, path, ExportFormat.Html, Theme: null), options);
        if (!ok) return ("500 Internal Server Error", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(message));
        try { return ("200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(File.ReadAllText(path))); }
        finally { File.Delete(path); }
    }

    private static Job? ReadJob(string[] args, Options options, string command, out int exit)
    {
        string? input = null;
        string? output = null;
        string? theme = null;
        var format = ExportFormat.Pdf;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--format" or "-f" when i + 1 < args.Length:
                    if (!TryFormat(args[++i], out format)) return Refuse(options, $"Unknown format: {args[i]}", out exit);
                    break;
                case "--out" or "-o" when i + 1 < args.Length:
                    output = args[++i];
                    break;
                case "--theme" when i + 1 < args.Length:
                    theme = args[++i];
                    break;
                case "--format" or "-f" or "--out" or "-o" or "--theme":
                    return Refuse(options, $"{args[i]} needs a value.", out exit);
                default:
                    if (args[i].StartsWith('-')) return Refuse(options, $"Unknown option: {args[i]}", out exit);
                    input ??= args[i];
                    break;
            }
        }

        if (input is null) return Refuse(options, $"{command} needs a document.", out exit);
        if (!File.Exists(input)) return Refuse(options, $"File not found: {input}", out exit);

        output ??= Path.ChangeExtension(input, "." + format.Extension());
        // A PDF or a page given in place of its document is read as text: the export would replace it.
        if (FilePaths.Same(Path.GetFullPath(output), Path.GetFullPath(input)))
            return Refuse(options, $"{command} would write over the document itself: {output}. Give another --out.", out exit);
        exit = 0;
        return new Job(input, output, format, theme);
    }

    private static Job? Refuse(Options options, string message, out int exit)
    {
        exit = options.Fail(message);
        return null;
    }

    private static (bool Ok, string Message, IReadOnlyList<string> Warnings) Build(Job job, Options options)
    {
        var input = Path.GetFullPath(job.Input);
        string source;
        try { source = TextFile.Read(input).Text; }
        catch (Exception ex) { return (false, $"{job.Input}: {ex.Message}", []); }

        var result = new ExportService().ExportAsync(
            source, MarkdownFile.Is(input), Path.GetDirectoryName(input), job.Output, job.Format,
            ExportTheme.Asciidoctor, job.Theme, new PdfExportOptions(null, false),
            CancellationToken.None, projectFolder: options.Project)
            .GetAwaiter().GetResult();
        return (result.IsSuccess, result.ErrorMessage ?? "", result.Warnings);
    }

    private static bool TryFormat(string value, out ExportFormat format)
    {
        format = value.ToLowerInvariant() switch
        {
            "pdf" => ExportFormat.Pdf,
            "pdf-landscape" or "landscape" => ExportFormat.PdfLandscape,
            "html" => ExportFormat.Html,
            "epub" => ExportFormat.Epub,
            "docbook" => ExportFormat.DocBook,
            "word" or "docx" => ExportFormat.Docx,
            _ => (ExportFormat)(-1),
        };
        return (int)format >= 0;
    }

    private static int Failed(Options options, string message)
    {
        if (options.Json) options.Output.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }));
        else options.Error.WriteLine(message);
        return 1;
    }

    private static int Unknown(string command, Options options)
    {
        options.Error.WriteLine($"Unknown command: {command}");
        Usage(options.Output);
        return 2;
    }

    private static void Usage(TextWriter writer) => writer.WriteLine(
        """
        Ascolotl command line

          ascolotl export <document> [--format pdf|pdf-landscape|html|epub|docbook|docx]
                                    [--out <file>] [--theme <theme.yml>] [--project <folder>]
          ascolotl import <file> [--out <file.adoc>]
          ascolotl check <file-or-folder> [--strict] [--project <folder>]
          ascolotl watch <document> [--format <format>] [--out <file>] [--theme <theme.yml>]
          ascolotl serve <document> [--port <number>]

        Options for every command:
          --project <folder>  the folder includes may reach across, as in the app
          --quiet, -q         print errors only
          --json              print one JSON object (export, import and check)
          --version           print the version
          -h, --help          print this text

        import converts a Word, Markdown, HTML, PDF or text file to AsciiDoc,
        beside it unless --out says where; its images go in a <name>-media folder.
        It never writes over a file or folder that is already there.

        check prints every parser problem and every document-check finding.
        It exits with 1 when an error is found, so a build can stop on it;
        --strict also exits with 1 on warnings.

        watch exports the document now, then again after each change.
        serve renders it to HTML at http://127.0.0.1:<port>/ on each request,
        and gives the page the images and style sheets of the document's folder.
        """);
}

internal sealed record Job(string Input, string Output, ExportFormat Format, string? Theme);

internal sealed class Options(TextWriter output, TextWriter error)
{
    public TextWriter Output { get; } = output;
    public TextWriter Error { get; } = error;
    public bool Quiet { get; private set; }
    public bool Json { get; private set; }
    public bool Strict { get; private set; }
    public bool ShowVersion { get; private set; }
    public string? Project { get; private set; }
    public string Port { get; private set; } = "8080";

    public static string[] Take(string[] args, Options options)
    {
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--quiet" or "-q") options.Quiet = true;
            else if (arg == "--json") options.Json = true;
            else if (arg == "--strict") options.Strict = true;
            else if (arg == "--version") options.ShowVersion = true;
            else if (arg == "--project" && i + 1 < args.Length) options.Project = args[++i];
            else if (arg == "--port" && i + 1 < args.Length) options.Port = args[++i];
            else rest.Add(arg);
        }
        return [.. rest];
    }

    public void Say(string message)
    {
        if (!Quiet) Output.WriteLine(message);
    }

    public int Fail(string message)
    {
        Error.WriteLine(message);
        return 2;
    }
}
