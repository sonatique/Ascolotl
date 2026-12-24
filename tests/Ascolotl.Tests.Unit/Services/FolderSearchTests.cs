using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Services;

public class FolderSearchTests
{
    private static string Folder(params (string Name, string Text)[] files)
    {
        var folder = Directory.CreateTempSubdirectory("search-").FullName;
        foreach (var (name, text) in files)
            File.WriteAllText(Path.Combine(folder, name), text);
        return folder;
    }

    [Fact]
    public void Documents_AreListedByPath_WhateverOrderTheDiskKeepsThem()
    {
        var folder = Folder(("z.adoc", "x"), ("a.md", "x"), ("m.adoc", "x"));
        try
        {
            var names = FolderSearch.Documents(folder).Select(Path.GetFileName).ToList();

            Assert.Equal(["a.md", "m.adoc", "z.adoc"], names);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FindsEveryLine_WithItsPosition()
    {
        var folder = Folder(("a.adoc", "one\nneedle here\n"), ("b.md", "no\nneedle\n"));
        try
        {
            var hits = FolderSearch.Find(folder, "needle");
            Assert.Equal(2, hits.Count);
            Assert.Equal(1, hits[0].Line);
            Assert.Equal(1, hits[0].Column);
            Assert.EndsWith("a.adoc", hits[0].Path);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WholeWordAndCase_AreHonoured()
    {
        var folder = Folder(("a.adoc", "cat catalog Cat\n"));
        try
        {
            Assert.Single(FolderSearch.Find(folder, "cat", matchCase: true, wholeWord: true));
            Assert.Single(FolderSearch.Find(folder, "Cat", matchCase: true, wholeWord: true));
            Assert.Equal(2, FolderSearch.Find(folder, "cat", matchCase: true).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void WholeWord_AppliesToRegexMatchesToo()
    {
        var folder = Folder(("a.adoc", "cat catalog Cat" + (char)10));
        try
        {
            Assert.Equal(2, FolderSearch.Find(folder, "cat|Cat", regex: true, wholeWord: true).Count);
            Assert.Equal(3, FolderSearch.Find(folder, "cat|Cat", regex: true).Count);
            Assert.Single(FolderSearch.Find(folder, "cat", matchCase: true, wholeWord: true, regex: true));
            Assert.Equal(2, FolderSearch.Find(folder, "cat", matchCase: true, regex: true).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Documents_DoNotComeFromDotFoldersOrPackageFolders()
    {
        var folder = Directory.CreateTempSubdirectory("search-").FullName;
        try
        {
            foreach (var name in new[] { "node_modules/x.md", ".git/y.adoc", "docs/z.adoc", "docs/.draft.adoc" })
            {
                var path = Path.Combine(folder, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "= Doc\n");
            }

            Assert.Equal([Path.Combine(folder, "docs", "z.adoc")], FolderSearch.Documents(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Documents_AreAsciiDocAndMarkdown_WhateverTheCase()
    {
        var folder = Folder(("a.adoc", ""), ("b.ASCIIDOC", ""), ("c.txt", ""), ("d.md", ""), ("e.adoc.bak", ""), ("f.Markdown", ""));
        try
        {
            Assert.Equal(["a.adoc", "b.ASCIIDOC", "d.md", "f.Markdown"],
                FolderSearch.Documents(folder).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Regex_FindsThePattern()
    {
        var folder = Folder(("a.adoc", "v1 v22 v333\n"));
        try
        {
            Assert.Equal(3, FolderSearch.Find(folder, @"v\d+", regex: true).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void FindsWordsInAFileInAnOlderEncoding()
    {
        var folder = Folder(("a.adoc", "x\n"));
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "old.adoc"), [.. "one\r\nCaf"u8, 0xE9, .. " here\r\n"u8]); // Windows-1252

            var hit = Assert.Single(FolderSearch.Find(folder, "café"));

            Assert.Equal((1, 1, "Café here"), (hit.Line, hit.Column, hit.Text));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
