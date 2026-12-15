using Ascolotl.Core.Editing;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Ascolotl.App.Views;

/// <summary>Colours AsciiDoc source in the editor (see <see cref="AsciiDocSyntax"/>),
/// or Markdown source (see <see cref="MarkdownSyntax"/>).</summary>
public sealed class AsciiDocColorizer : DocumentColorizingTransformer
{
    private static readonly IReadOnlyDictionary<SyntaxKind, string> Light = new Dictionary<SyntaxKind, string>
    {
        [SyntaxKind.Heading] = "#C2416C",
        [SyntaxKind.Attribute] = "#A9732B",
        [SyntaxKind.BlockTitle] = "#7A6F99",
        [SyntaxKind.Delimiter] = "#76736E",
        [SyntaxKind.Comment] = "#76736E",
        [SyntaxKind.ListMarker] = "#D94F7A",
        [SyntaxKind.Admonition] = "#A9732B",
        [SyntaxKind.Macro] = "#3E6C9E",
        [SyntaxKind.Monospace] = "#8A5A44",
    };

    private static readonly IReadOnlyDictionary<SyntaxKind, string> Dark = new Dictionary<SyntaxKind, string>
    {
        [SyntaxKind.Heading] = "#F0889E",
        [SyntaxKind.Attribute] = "#D8A55E",
        [SyntaxKind.BlockTitle] = "#B6A6D8",
        [SyntaxKind.Delimiter] = "#89847E",
        [SyntaxKind.Comment] = "#89847E",
        [SyntaxKind.ListMarker] = "#E8608A",
        [SyntaxKind.Admonition] = "#D8A55E",
        [SyntaxKind.Macro] = "#86AEDB",
        [SyntaxKind.Monospace] = "#D4A48C",
    };

    private Dictionary<SyntaxKind, IBrush> _brushes = Brushes(Light);

    public void UseTheme(bool dark) => _brushes = Brushes(dark ? Dark : Light);

    public bool Markdown { get; set; }

    /// <summary>Set for a block open on the page, with the page's code font: the words look as the page shows
    /// them, bold, italic and code included, and only their marks are coloured.</summary>
    public FontFamily? PageCodeFont { get; set; }

    private static Dictionary<SyntaxKind, IBrush> Brushes(IReadOnlyDictionary<SyntaxKind, string> palette)
        => palette.ToDictionary(p => p.Key, p => (IBrush)new SolidColorBrush(Color.Parse(p.Value)));

    protected override void ColorizeLine(DocumentLine line)
    {
        var text = CurrentContext.Document.GetText(line);
        foreach (var span in Markdown ? MarkdownSyntax.Classify(text) : AsciiDocSyntax.Classify(text))
        {
            var brush = _brushes[span.Kind];
            var emphasis = span.Kind is SyntaxKind.Heading or SyntaxKind.Admonition;
            var italic = span.Kind is SyntaxKind.Comment;
            if (PageCodeFont is not null && span.Kind == SyntaxKind.Heading)
            {
                Mark(line, span.Start, text.AsSpan(span.Start).IndexOfAnyExcept('=', '#', ' '));
                continue;
            }
            ChangeLinePart(line.Offset + span.Start, line.Offset + span.Start + span.Length, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                if (PageCodeFont is { } code && span.Kind == SyntaxKind.Monospace)
                    element.TextRunProperties.SetTypeface(new Typeface(code, element.TextRunProperties.Typeface.Style, element.TextRunProperties.Typeface.Weight));
                if (emphasis || italic)
                {
                    var face = element.TextRunProperties.Typeface;
                    element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily,
                        italic ? FontStyle.Italic : face.Style,
                        emphasis ? FontWeight.SemiBold : face.Weight));
                }
            });
        }
        if (PageCodeFont is null) return;
        foreach (var run in InlineEmphasis.Find(text, Markdown))
        {
            ChangeLinePart(line.Offset + run.Start, line.Offset + run.Start + run.Length, element =>
            {
                var face = element.TextRunProperties.Typeface;
                element.TextRunProperties.SetTypeface(new Typeface(face.FontFamily,
                    run.Italic ? FontStyle.Italic : face.Style, run.Bold ? FontWeight.Bold : face.Weight));
            });
            Mark(line, run.Start, run.Mark);
            Mark(line, run.Start + run.Length - run.Mark, run.Mark);
        }
    }

    private void Mark(DocumentLine line, int start, int length)
    {
        if (length > 0)
            ChangeLinePart(line.Offset + start, line.Offset + start + length,
                element => element.TextRunProperties.SetForegroundBrush(_brushes[SyntaxKind.Delimiter]));
    }
}
