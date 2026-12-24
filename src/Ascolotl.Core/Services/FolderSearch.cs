using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Ascolotl.Core.Models;

namespace Ascolotl.Core.Services;

public sealed record SearchHit(string Path, int Line, int Column, string Text);

public static class FolderSearch
{
    /// <summary>The matching lines, at most <paramref name="maxResults"/>; a bad pattern finds nothing.</summary>
    public static IReadOnlyList<SearchHit> Find(
        string root, string query, bool matchCase = false, bool wholeWord = false, bool regex = false,
        int maxResults = 1000, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(query) || !Directory.Exists(root)) return [];

        Regex? pattern = null;
        if (regex)
        {
            try
            {
                pattern = new Regex(query, matchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException)
            {
                return [];
            }
        }

        var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var hits = new List<SearchHit>();
        foreach (var file in Documents(root))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var lineNumber = 0;
                using var lines = new StringReader(TextFile.Read(file).Text); // in its own encoding, as the editor opens it
                while (lines.ReadLine() is { } line)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (pattern is not null)
                    {
                        foreach (Match m in pattern.Matches(line))
                        {
                            if (wholeWord && !Bounded(line, m.Index, m.Length)) continue;
                            hits.Add(new SearchHit(file, lineNumber, m.Index + 1, line));
                            if (hits.Count >= maxResults) return hits;
                        }
                    }
                    else
                    {
                        var index = line.IndexOf(query, comparison);
                        while (index >= 0)
                        {
                            if (!wholeWord || Bounded(line, index, query.Length))
                            {
                                hits.Add(new SearchHit(file, lineNumber, index + 1, line));
                                if (hits.Count >= maxResults) return hits;
                            }
                            var next = index + Math.Max(1, query.Length);
                            index = next < line.Length ? line.IndexOf(query, next, comparison) : -1;
                        }
                    }
                    lineNumber++;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return hits;
    }

    private static bool Bounded(string line, int start, int length)
    {
        var before = start == 0 || !IsWord(line[start - 1]);
        var after = start + length >= line.Length || !IsWord(line[start + length]);
        return before && after;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The folder's AsciiDoc and Markdown files by path, dot-files left out. Dot-folders and
    /// build or package folders (.git, node_modules, bin) are not walked at all.</summary>
    public static IEnumerable<string> Documents(string root)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            MaxRecursionDepth = 64,
        };
        return new FileSystemEnumerable<string>(root, (ref FileSystemEntry e) => e.ToFullPath(), options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.FileName[0] != '.' && IsDocument(e.FileName),
            ShouldRecursePredicate = (ref FileSystemEntry e) => !IgnoredFolder(e.FileName),
        }.Order(StringComparer.Ordinal);
    }

    private static readonly string[] DocumentExtensions = [".adoc", ".asciidoc", .. MarkdownFile.Extensions];

    private static bool IsDocument(ReadOnlySpan<char> name)
    {
        foreach (var extension in DocumentExtensions)
            if (name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static readonly string[] IgnoredFolders =
        ["bin", "obj", "node_modules", "target", "build", "dist", "out", "vendor"];

    private static bool IgnoredFolder(ReadOnlySpan<char> name)
    {
        if (name.Length == 0 || name[0] == '.') return true; // .git, .vs, .venv
        foreach (var folder in IgnoredFolders)
            if (name.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
