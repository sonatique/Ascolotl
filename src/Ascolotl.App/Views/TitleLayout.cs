using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Avalonia;
using AdocNet.Layout;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Ascolotl.App.Services;
using Ascolotl.Core.Services;
using Ascolotl.Export;

namespace Ascolotl.App.Views;

/// <summary>The document title as a block of the page, to edit in place. The parser keeps its text only, so
/// the line it was written on is looked for in the source.</summary>
public sealed partial class TitleLayout(string title) : BlockLayout
{
    public string Title { get; } = title;

    /// <summary>How far into its line the words start: past the <c>= </c> or <c># </c>.</summary>
    internal int Marker { get; private init; }

    /// <summary>The title of <paramref name="layout"/> with its place in <paramref name="source"/>; null when it isn't
    /// written there as a line of its own: it comes from an included file or a front matter key.</summary>
    public static TitleLayout? Of(DocumentLayout layout, string source, bool markdown, IReadOnlyList<LineOrigin>? origins)
    {
        if (string.IsNullOrWhiteSpace(layout.Title)) return null;
        var range = markdown ? InMarkdown(source) : InAsciiDoc(source, layout.Title, origins);
        // A line that shows as a heading further down is that heading, not the title.
        return range is not var (found, marker) || layout.Children.Any(b => b.Source.Start.Line == found.Start.Line) ? null
            : new TitleLayout(layout.Title) { Source = found, Marker = marker };
    }

    /// <summary>The first level 0 heading, as the parser takes it: on the lines left once includes and conditions are worked out.</summary>
    private static (SourceRange Range, int Marker)? InAsciiDoc(string source, string title, IReadOnlyList<LineOrigin>? origins)
    {
        var lines = source.Split('\n');
        var map = IncludeExpansionMap.FromLineOrigins(origins);
        var (included, comment) = (false, false);
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0 || map[i] >= lines.Length)
            {
                included = true;
                continue;
            }
            var line = lines[map[i]].TrimEnd();
            if (line.Length >= 4 && line.AsSpan().IndexOfAnyExcept('/') < 0) comment = !comment;
            if (comment || !line.StartsWith("= ", StringComparison.Ordinal)) continue;
            // Below an include, which may hold the title itself: only the same words are sure to be it.
            if (included && line[2..].Trim() != title) return null;
            return (new SourceRange(new SourcePosition(i + 1, 1), new SourcePosition(i + 1, line.Length)), line.Length - line[1..].TrimStart().Length);
        }
        return null;
    }

    private static (SourceRange Range, int Marker)? InMarkdown(string source)
    {
        var body = FrontMatterLayout.Of(source) is { } frontMatter ? frontMatter.Source.End.Line : 0;
        var from = 0;
        for (; body > 0; body--) from = source.IndexOf('\n', from) is var end and >= 0 ? end + 1 : source.Length;
        if (Heading().Match(source, from) is not { Success: true } m) return null;
        var heading = m.Groups["heading"];
        var first = source.AsSpan(0, heading.Index).Count('\n') + 1;
        var column = heading.Index - (heading.Index == 0 ? 0 : source.LastIndexOf('\n', heading.Index - 1) + 1) + 1;
        var lastLine = heading.Value[(heading.Value.LastIndexOf('\n') + 1)..];
        return lastLine.Length == heading.Length
            ? (new SourceRange(new SourcePosition(first, column), new SourcePosition(first, column + heading.Length - 1)),
                heading.Length - heading.Value[1..].TrimStart().Length)
            : (new SourceRange(new SourcePosition(first, column), new SourcePosition(first + 1, lastLine.Length)), 0);
    }

    /// <summary>Above a title the parser allows blank lines, comments and link definitions: past them, "# Title" or a line underlined with =.</summary>
    [GeneratedRegex(@"\G(?>\s+|<!--[\s\S]*?-->|\[[^\]\n]+\]:[^\n]*)*(?<heading>#(?=[ \t])[^\r\n]*[^\s]|[^\r\n#][^\r\n]*\r?\n {0,3}=+)[ \t]*\r?(?:\n|\z)")]
    private static partial Regex Heading();

    /// <summary>The title as one heading line; <paramref name="styled"/> with a theme's own weight and gap below.</summary>
    public TextBlock Render(AvaloniaRenderTheme theme, double? styledGap)
    {
        var text = new TextBlock
        {
            FontWeight = styledGap is null ? FontWeight.Bold : FontWeight.Normal,
            FontSize = theme.DocumentTitleFontSize,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, styledGap ?? 12),
            FontFamily = theme.HeadingFont ?? FontFamily.Default,
            Background = Brushes.Transparent, // a click beside the letters is on it too
        };
        // No heading colour: the page's text colour, as AdocNet's headings take; a null brush draws nothing.
        if (theme.HeadingForeground(0) is { } colour) text.Foreground = colour;
        var words = new Run(TitlePageLayout.PlainTitle(Title));
        // Its place in the source: a click puts the caret there.
        if (!Source.IsNone)
            AvaloniaRenderer.SetSourceRange(words, Source with { Start = Source.Start with { Column = Source.Start.Column + Marker } });
        text.Inlines!.Add(words);
        return text;
    }
}
