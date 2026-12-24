using AdocNet;

namespace Ascolotl.Core.Services;

/// <summary>
/// Reads <c>include::</c> targets for the preview and every export. Includes
/// may leave the document's folder (a shared <c>../copyright.adoc</c>, as with
/// Asciidoctor's CLI), but not the folder open in the app, else the document's
/// Git repository, else its own folder: a page in a cloned repository must not
/// pull <c>~/.ssh/id_rsa</c> into an exported site. Links can't lead out either.
/// Nor are includes ever read from another computer (Windows
/// would sign in to it over SMB and hand it the user's NTLM hash) or from a
/// device file (<c>/dev/zero</c> never ends), and never past
/// <see cref="MaxChars"/>.
/// </summary>
public sealed class LocalIncludeReader(string? baseDirectory, string? projectFolder = null) : IIncludeReader
{
    private readonly string? _root = IncludeRoot(baseDirectory, projectFolder);

    public const int MaxChars = 16 * 1024 * 1024;

    // One parse's budget: files that each include the next several times would
    // otherwise multiply into billions of reads (a new reader serves each parse).
    public const int MaxReads = 5_000;
    public const long MaxTotalChars = 64L * 1024 * 1024;

    // Why a file is refused: in the parser's message, said in the interface language by ParserMessages.
    internal const string NetworkNotRead = "network and device paths are not read";
    internal const string OutsideNotRead = "files outside the project, repository or document folder are not read";
    private int _reads;
    private long _totalChars;

    // Decoded text of unchanged files, kept across parses (bounded, keyed by mtime and length).
    private sealed record CachedInclude(DateTime Stamp, long Length, string Text);
    private static readonly Dictionary<string, CachedInclude> IncludeCache = new(StringComparer.Ordinal);
    private static readonly object IncludeCacheLock = new();
    private const int MaxCachedIncludes = 128;
    private const long MaxCachedChars = 32L * 1024 * 1024;
    private static long _cachedChars;

    // RealPath asks the file system about every folder on the way, so one parse resolves
    // each folder and each path once: Exists and Read ask about the same path, a book's
    // chapters share folders, and documents include the same files again and again.
    private string? _realRoot;
    private readonly Dictionary<string, bool> _outside = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);

    /// <summary>Parse settings shared by the preview and all exports.</summary>
    public static ParseOptions ParseOptions(string? basePath, IReadOnlyDictionary<string, string>? attributes = null,
        string? projectFolder = null) => new()
    {
        BaseDirectory = basePath,
        IncludeMaxDepth = 10,
        AllowUriRead = false,
        // Safe mode would also block ../ includes; this reader does the guarding.
        SafeMode = SafeMode.Unsafe,
        Attributes = attributes,
        IncludeReader = new LocalIncludeReader(basePath, projectFolder),
    };

    // A blocked path "exists" so that Read's refusal reaches the diagnostics.
    public bool Exists(string path) => IsBlocked(path, baseDirectory) || OutsideRoot(path) || File.Exists(path);

    public string Read(string path)
    {
        if (IsBlocked(path, baseDirectory))
            throw new IOException(NetworkNotRead);
        if (OutsideRoot(path))
            throw new IOException(OutsideNotRead);
        if (++_reads > MaxReads || _totalChars > MaxTotalChars)
            throw new IOException($"the document includes more than {MaxReads} files or {MaxTotalChars / (1024 * 1024)} MB in all");

        var info = new FileInfo(path);
        var stamp = info.LastWriteTimeUtc;
        var length = info.Length;
        lock (IncludeCacheLock)
        {
            if (IncludeCache.TryGetValue(path, out var cached) && cached.Stamp == stamp && cached.Length == length)
            {
                _totalChars += cached.Text.Length;
                return cached.Text;
            }
        }

        if (length > MaxChars)
            throw new IOException($"larger than {MaxChars / (1024 * 1024)} MB");

        var text = TextFile.Read(path).Text; // in its own encoding, as the document itself is read
        if (text.Length > MaxChars)
            throw new IOException($"larger than {MaxChars / (1024 * 1024)} MB");

        lock (IncludeCacheLock)
        {
            if (IncludeCache.Count >= MaxCachedIncludes || _cachedChars + text.Length > MaxCachedChars)
            {
                IncludeCache.Clear();
                _cachedChars = 0;
            }
            IncludeCache[path] = new CachedInclude(stamp, length, text);
            _cachedChars += text.Length;
        }

        _totalChars += text.Length;
        return text;
    }

    /// <summary>
    /// The folder includes stay in: the one open in the app when it holds the document,
    /// else the document's Git repository, else the document's folder. Null for an
    /// unsaved document, whose includes are the user's own typing.
    /// </summary>
    internal static string? IncludeRoot(string? baseDirectory, string? projectFolder)
    {
        if (baseDirectory is null) return null;
        var dir = Path.GetFullPath(baseDirectory);
        if (projectFolder is not null && IsInside(dir, Path.GetFullPath(projectFolder)))
            return Path.GetFullPath(projectFolder);
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
            if (Path.Exists(Path.Combine(d.FullName, ".git")))
                return d.FullName;
        return dir;
    }

    private bool OutsideRoot(string path)
    {
        if (_root is null) return false;
        if (_outside.TryGetValue(path, out var outside)) return outside;
        try
        {
            // By name, then as the system opens it: links, even chained or followed by "..", may lead out.
            outside = !IsInside(Path.GetFullPath(path), _root)
                || !IsInside(RealPath(path, _folders), _realRoot ??= RealPath(_root, _folders));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            outside = true;
        }
        return _outside[path] = outside;
    }

    /// <summary>The path with every link on the way resolved, one name at a time, as the system
    /// opens it: on Linux and macOS a ".." after a link goes up from the link's target.</summary>
    /// <param name="folders">Folders already resolved, by name. The walk takes one name at a time,
    /// so after a folder's names it stands where that folder's own walk ends: only the last name is left.</param>
    internal static string RealPath(string path, Dictionary<string, string>? folders = null)
    {
        var start = OperatingSystem.IsWindows() || Path.IsPathRooted(path) ? path : Path.Combine(Directory.GetCurrentDirectory(), path);
        if (OperatingSystem.IsWindows()) start = Path.GetFullPath(start); // Windows takes ".." by name
        var real = Path.GetPathRoot(start)!;
        var rest = start[real.Length..];
        if (folders is not null && Path.GetDirectoryName(start) is { } folder)
        {
            if (!folders.TryGetValue(folder, out var realFolder))
                folders[folder] = realFolder = RealPath(folder); // whole walk, not recursion: paths can be deep
            real = realFolder;
            rest = Path.GetFileName(start);
        }
        var names = new Stack<string>();
        Push(rest);
        for (var links = 0; names.Count > 0;)
        {
            var name = names.Pop();
            if (name == ".") continue;
            if (name == "..")
            {
                real = Path.GetDirectoryName(real) ?? real;
                continue;
            }
            var next = Path.Combine(real, name);
            FileSystemInfo item = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (item.LinkTarget is not { } target)
            {
                real = next;
                continue;
            }
            if (++links > 40) throw new IOException("too many links");
            if (Path.IsPathRooted(target)) real = Path.GetPathRoot(target)!;
            Push(Path.IsPathRooted(target) ? target[real.Length..] : target);
        }
        return real;

        void Push(string rest)
        {
            foreach (var part in rest.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries).Reverse())
                names.Push(part);
        }
    }

    private static bool IsInside(string path, string folder)
    {
        var comparison = FilePaths.Comparison;
        var root = Path.TrimEndingDirectorySeparator(folder); // keeps C:\ and / whole
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.Equals(root, comparison) || path.StartsWith(prefix, comparison);
    }

    /// <summary>
    /// True for a path on another computer (<c>\\server</c>, <c>//server</c>,
    /// including <c>\\?\</c>, <c>\\.\</c> and <c>\??\</c> device paths) unless the
    /// document itself lives on that same server, and for Unix device and kernel
    /// files. The path is made absolute first, so <c>..</c> cannot walk into them.
    /// </summary>
    public static bool IsBlocked(string path, string? baseDirectory)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return true;
        }
        // Both forms: the full one resolves .., the raw one keeps what GetFullPath
        // rewrites per OS (Unix collapses //server, Windows roots /dev on C:).
        return IsBlockedForm(path, baseDirectory) || IsBlockedForm(full, baseDirectory);
    }

    private static bool IsBlockedForm(string path, string? baseDirectory)
    {
        var p = path.Replace('\\', '/');
        // \??\ is the NT object namespace: \??\UNC\server reaches SMB like \\server.
        if (p.StartsWith("/dev/", StringComparison.Ordinal) || p.StartsWith("/proc/", StringComparison.Ordinal)
            || p.StartsWith("/sys/", StringComparison.Ordinal) || p.StartsWith("/??/", StringComparison.Ordinal))
            return true;
        if (!p.StartsWith("//", StringComparison.Ordinal))
            return false;
        var server = ServerPrefix(p);
        return server is "//?/" or "//./"
            || baseDirectory is null
            || !string.Equals(server, ServerPrefix(baseDirectory.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary><c>//server/</c> for a network path, else null.</summary>
    private static string? ServerPrefix(string p)
    {
        if (!p.StartsWith("//", StringComparison.Ordinal))
            return null;
        var end = p.IndexOf('/', 2);
        return end < 0 ? p + "/" : p[..(end + 1)];
    }
}
