using AdocNet;
using AdocNet.Ast;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Resources;

namespace Ascolotl.Core.Services;

/// <summary>
/// Checks an AsciiDoc document for mistakes the parser accepts: an anchor id used twice, cross-references to missing anchors or files, and images that are not there.
/// Every finding comes from the parse the preview draws from, and joins the parser's in the Problems list. A repeated block id the parser warns about is not reported a second time.
/// </summary>
public static class DocumentLinter
{
    /// <param name="baseDirectory">The document's folder; null for an unsaved document, whose files are not checked.</param>
    /// <param name="source">The text the parse was made from; null when it is not at hand.</param>
    public static List<DocumentDiagnostic> Lint(
        ParseResult parsed, bool markdown, string? baseDirectory, string? source = null,
        CancellationToken cancellationToken = default)
    {
        var findings = new List<DocumentDiagnostic>();
        if (markdown || parsed.Document is not { } document) return findings;

        var imagesDir = Attribute(document.Attributes, "imagesdir") ?? "";
        var exists = new Dictionary<string, bool>(StringComparer.FromComparison(FilePaths.Comparison));
        var anchors = new HashSet<string>(StringComparer.Ordinal);
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var xrefs = new List<(SourcePosition Start, SourcePosition End, string Path, string? Id)>();
        var images = new List<(SourcePosition Start, SourcePosition End, string Target)>();
        var places = new Dictionary<TableCellNode, SourcePosition>();
        string[]? lines = null;

        Visit(document);

        foreach (var (start, end, written, writtenId) in xrefs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // <<Getting Started>>: a heading's title, as the export resolves it.
            if (writtenId is null && titles.Contains(written)) continue;
            var (path, id) = (written, writtenId);
            // <<install#prereqs>> names a file and an anchor in it, as xref:install#prereqs[] does.
            var hash = path.IndexOf('#');
            if (hash >= 0) (path, id) = (path[..hash], path[(hash + 1)..]);
            // A file named before the # is a document: without an extension it is an .adoc one.
            if (id is not null && path.Length > 0 && !Path.HasExtension(path)) path += ".adoc";
            if (path.Length == 0)
            {
                // xref:#id[]: an anchor in this document, or in one of its includes.
                if (id is { Length: > 0 } local && !anchors.Contains(local))
                    Report(start, end, string.Format(Strings.LintUnknownXref, local));
                continue;
            }
            if (!NamesAFile(path))
            {
                // xref:some-anchor[]: an anchor, not a path.
                if (!anchors.Contains(path))
                    Report(start, end, string.Format(Strings.LintUnknownXref, path));
                continue;
            }
            if (Remote(path)) continue;
            // An unsaved document has no folder to look in: its files sit beside the future save.
            if (!Exists(Resolve(path, baseDirectory), exists))
            {
                var target = id is { Length: > 0 } ? $"{path}#{id}" : path;
                Report(start, end, string.Format(Strings.LintMissingXrefFile, target));
            }
        }

        foreach (var (start, end, target) in images)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Remote(imagesDir) || Remote(target)) continue;
            var relative = imagesDir.Length == 0 ? target : Path.Combine(imagesDir, target);
            if (!Exists(Resolve(relative, baseDirectory), exists))
                Report(start, end, string.Format(Strings.LintMissingImage, target));
        }

        return findings;

        void Visit(AstNode node)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A heading's generated id and an explicit [[id]] or [#id] both land here.
            // A repeat the parser warns about is not said twice; it misses one after a sentence anchor or in a ==== block.
            if (node is BlockNode { Id: { Length: > 0 } id } && !anchors.Add(id)
                && !parsed.Diagnostics.Any(d => d.Message == $"Duplicate anchor ID '{id}'"))
                Report(node.Source.Start, node.Source.End, string.Format(Strings.LintDuplicateAnchor, id));
            // A bibliography entry's [[[id]]] is kept apart from the block ids.
            if (node is BibliographyEntryNode { RefId: { Length: > 0 } refId })
                anchors.Add(refId);

            // The export takes a block's reftext, else a heading's title.
            if (node is BlockNode { Reftext: { Length: > 0 } reftext })
                titles.Add(reftext);
            else if (node is SectionNode section)
                titles.Add(section.Title);

            if (node is BlockImageNode blockImage)
                images.Add((node.Source.Start, node.Source.End, blockImage.Target));

            if (node is TableRowNode row)
                Place(row);

            foreach (var (inline, origin) in Inlines(node))
                Inline(inline, origin.IsNone ? node.Source.Start : origin);

            foreach (var child in node.Children)
                Visit(child);
        }

        // The inline nodes of a block, each with the position of the text it was
        // read from: a heading's title past its ==, a list item's words past the
        // marker, a description's past the ::, a cell's past its | or delimiter.
        IEnumerable<(InlineNode Inline, SourcePosition Origin)> Inlines(AstNode node) => node switch
        {
            ParagraphNode paragraph => paragraph.Inlines.Select(inline => (inline, paragraph.Source.Start)),
            ListItemNode item => item.Inlines.Select(inline =>
                (inline, item.ContentStart.IsNone ? item.Source.Start : item.ContentStart)),
            TableCellNode cell => cell.Inlines.Select(inline =>
                (inline, places.TryGetValue(cell, out var place) ? place : cell.Source.Start)),
            AdmonitionNode admonition => admonition.Inlines.Select(inline => (inline, AdmonitionStart(admonition))),
            SectionNode section => section.TitleInlines.Select(inline => (inline, TitleStart(section))),
            DescriptionItemNode item => item.TermInlines.Select(inline => (inline, item.Source.Start))
                .Concat(item.DescriptionInlines.Select(inline =>
                    (inline, item.DescriptionStart.IsNone ? item.Source.Start : item.DescriptionStart))),
            _ => [],
        };

        // An admonition written as "NOTE: text" starts at its marker; the words begin
        // after the colon and the spaces behind it. A block admonition's text is the
        // first thing on its line, so its start is already the words'.
        SourcePosition AdmonitionStart(AdmonitionNode admonition)
        {
            var start = admonition.Source.Start;
            var line = SourceLine(start.Line);
            if (line is null || start.Column < 1 || start.Column > line.Length) return start;
            var rest = line[(start.Column - 1)..];
            if (admonition.Text is { Length: > 0 } words && rest.StartsWith(words, StringComparison.Ordinal)) return start;
            var marker = admonition.AdmonitionType + ":";
            if (!rest.StartsWith(marker, StringComparison.OrdinalIgnoreCase)) return start;
            var at = marker.Length;
            while (at < rest.Length && char.IsWhiteSpace(rest[at])) at++;
            return new SourcePosition(start.Line, start.Column + at);
        }

        // A separated table (CSV, DSV, TSV) gives every cell of a row the row's own span,
        // so the cell's own text says where it begins: found in the row's line, in order.
        // A cell of a |=== table carries a span and needs no look.
        void Place(TableRowNode row)
        {
            var line = SourceLine(row.Source.Start.Line);
            if (line is null) return;
            var at = row.Source.Start.Column - 1;
            if (at < 0 || at > line.Length) return;
            foreach (var child in row.Children)
            {
                if (child is not TableCellNode cell) continue;
                if (cell.Source.Start.Line != row.Source.Start.Line
                    || cell.Source.Start.Column != row.Source.Start.Column) continue;
                var found = line.IndexOf(cell.Text, at, StringComparison.Ordinal);
                if (found < 0) continue; // a text the line spells otherwise keeps the row's start
                places[cell] = new SourcePosition(row.Source.Start.Line, found + 1);
                at = found + cell.Text.Length;
            }
        }

        // The editor's own line of text, or null when the line came from an include or
        // there is no text: a finding inside an include shows its file and line only.
        string? SourceLine(int astLine)
        {
            if (source is null) return null;
            var (file, number) = At(parsed, astLine);
            if (file is not null) return null;
            lines ??= source.Split('\n');
            return number >= 1 && number <= lines.Length ? lines[number - 1].TrimEnd('\r') : null;
        }

        void Inline(InlineNode inline, SourcePosition origin)
        {
            // Inline positions are relative to the block's text, 1-based.
            var start = Absolute(inline.Source.Start, origin);
            var end = Absolute(inline.Source.End, origin);
            switch (inline)
            {
                case InlineAnchorNode anchor:
                    // The parser counts the ids of blocks, not of the anchors that sit
                    // inside a sentence, so a repeat of one of those is reported here.
                    if (!anchors.Add(anchor.Id))
                        Report(start, end, string.Format(Strings.LintDuplicateAnchor, anchor.Id));
                    break;
                case CrossReferenceInlineNode xref:
                    xrefs.Add((start, end, xref.Target, null));
                    break;
                case InterDocumentXrefNode xref:
                    xrefs.Add((start, end, xref.Path, xref.Id));
                    break;
                case InlineImageNode image:
                    images.Add((start, end, image.Target));
                    break;
                case StrongInlineNode strong:
                    foreach (var child in strong.Children) Inline(child, origin);
                    break;
                case EmphasisInlineNode emphasis:
                    foreach (var child in emphasis.Children) Inline(child, origin);
                    break;
                case HighlightInlineNode highlight:
                    foreach (var child in highlight.Children) Inline(child, origin);
                    break;
                case FootnoteInlineNode footnote:
                    // A footnote's words are parsed on their own: they count from past its "footnote:id[".
                    var words = new SourcePosition(start.Line, start.Column + "footnote:".Length + (footnote.Id?.Length ?? 0) + 1);
                    foreach (var child in footnote.Inlines) Inline(child, words);
                    break;
            }
        }

        void Report(SourcePosition start, SourcePosition end, string message)
        {
            var (file, number) = At(parsed, start.Line);
            if (file is null)
            {
                var column = Math.Max(1, start.Column);
                var endColumn = Math.Max(column, end.Line == start.Line ? end.Column + 1 : column);
                // The parse counts columns with each {attribute} expanded (see upstream-reports.md):
                // a finding pushed past the end of its line moves back onto it, not onto the whole line.
                if (SourceLine(start.Line) is { } text && endColumn > text.Length + 1)
                {
                    var over = endColumn - (text.Length + 1);
                    (column, endColumn) = (Math.Max(1, column - over), endColumn - over);
                }
                findings.Add(new DocumentDiagnostic(number - 1, column, endColumn,
                    Models.DiagnosticSeverity.Warning, message, Category: DiagnosticCategory.Lint));
                return;
            }
            // Inside an included file: the editor cannot show that line, so say where it is.
            findings.Add(new DocumentDiagnostic(-1, 1, 1, Models.DiagnosticSeverity.Warning, message,
                Path.GetFileName(file), number, Category: DiagnosticCategory.Lint));
        }
    }

    /// <summary>Where a heading's title text begins, as the layout draws it: the parser
    /// gives the position for Markdown, and an AsciiDoc heading's marker is
    /// <c>(Level + 1)</c> equals signs and one space.</summary>
    private static SourcePosition TitleStart(SectionNode section)
    {
        if (!section.TitleStart.IsNone) return section.TitleStart;
        var start = section.Source.Start;
        return start.IsNone ? start : new(start.Line, start.Column + section.Level + 2);
    }

    /// <summary>An inline position made absolute: the text's position plus the inline's
    /// offset within it. Only the first line takes the text's column — a later line
    /// begins where the source line does.</summary>
    private static SourcePosition Absolute(SourcePosition inline, SourcePosition origin)
    {
        if (inline.IsNone) return origin;
        if (origin.IsNone) return inline;
        return new(origin.Line + inline.Line - 1,
            inline.Line == 1 ? origin.Column + inline.Column - 1 : inline.Column);
    }

    /// <summary>Where an AST line is: the editor line, or the included file and its line.
    /// A line with no origin keeps the AST's own number.</summary>
    private static (string? File, int Line) At(ParseResult parsed, int astLine)
    {
        var origins = parsed.LineOrigins;
        if (origins is null || astLine < 1 || astLine > origins.Count) return (null, astLine);
        var origin = origins[astLine - 1];
        if (origin.IsNone || origin.SourceLine < 1) return (null, astLine);
        // The parser marks the content an include brings: it belongs to that file, not here.
        if (origin.IsSynthetic && !string.IsNullOrEmpty(origin.SourceFile))
            return (origin.SourceFile, origin.SourceLine);
        return (null, origin.SourceLine);
    }

    private static string? Attribute(IReadOnlyDictionary<string, string>? attributes, string name) =>
        attributes is not null && attributes.TryGetValue(name, out var value) ? value : null;

    private static bool Remote(string target) =>
        AssetPath.IsUri(target) // http:, data:, mailto: and the rest, as the export tells them from paths
        || target.StartsWith("//", StringComparison.Ordinal)
        || target.StartsWith("\\\\", StringComparison.Ordinal); // a network share: never wait on it

    private static bool NamesAFile(string target) =>
        target.Contains('/') || target.Contains('\\')
        || DocumentExtensions.Any(e => target.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] DocumentExtensions =
        [".adoc", ".asciidoc", ".ad", ".md", ".markdown", ".html", ".htm", ".pdf", ".xml", ".txt"];

    /// <summary>The file's full path, or null when there is none to check: an unsaved
    /// document has no folder, a path the platform refuses is nobody's finding, and a
    /// path on another computer is never asked for, as the preview never reads it.</summary>
    private static string? Resolve(string path, string? baseDirectory)
    {
        if (baseDirectory is null) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(baseDirectory, path.Replace('/', Path.DirectorySeparatorChar)));
            // /\server/x.png turns into \\server\x.png: a look there sends the user's
            // Windows sign-in to that server.
            return LocalIncludeReader.IsBlocked(full, baseDirectory) ? null : full;
        }
        catch
        {
            return null;
        }
    }

    private static bool Exists(string? path, Dictionary<string, bool> cache)
    {
        if (path is null) return true;
        if (!cache.TryGetValue(path, out var known))
        {
            try { known = File.Exists(path); }
            catch { known = true; } // a path that cannot be read is not a missing file
            cache[path] = known;
        }
        return known;
    }
}
