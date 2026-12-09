using AdocNet.Importers.Editing;
using static Ascolotl.Core.Editing.AsciiDocSyntax;

namespace Ascolotl.Core.Editing;

/// <summary>
/// Line-by-line Markdown colouring for the source editor, in the same palette as
/// <see cref="AsciiDocSyntax"/>. The grammar is AdocNet's
/// (<see cref="AdocNet.Importers.Editing.MarkdownSyntax"/>), so the editor colours
/// what the Markdown parser reads; this maps its kinds onto the editor's.
/// </summary>
public static class MarkdownSyntax
{
    public static IReadOnlyList<Span> Classify(string line)
        => [.. AdocNet.Importers.Editing.MarkdownSyntax.Classify(line).Select(s => new Span(s.Start, s.Length, Kind(s.Kind)))];

    private static SyntaxKind Kind(MarkdownSyntaxKind kind) => kind switch
    {
        MarkdownSyntaxKind.Heading => SyntaxKind.Heading,
        MarkdownSyntaxKind.Delimiter => SyntaxKind.Delimiter,
        MarkdownSyntaxKind.Comment => SyntaxKind.Comment,
        MarkdownSyntaxKind.ListMarker => SyntaxKind.ListMarker,
        MarkdownSyntaxKind.Admonition => SyntaxKind.Admonition,
        MarkdownSyntaxKind.Monospace => SyntaxKind.Monospace,
        _ => SyntaxKind.Macro,
    };
}
