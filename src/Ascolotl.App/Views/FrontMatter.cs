using System.Text.RegularExpressions;
using AdocNet;
using AdocNet.Avalonia;
using AdocNet.Layout;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Ascolotl.App.Views;

/// <summary>A Markdown file's YAML front matter. The parser keeps it as attributes only, as the exports
/// want it; the preview shows it as a block at the top, its keys coloured.</summary>
public sealed partial class FrontMatterLayout(string text) : BlockLayout
{
    public string Text { get; } = text;

    /// <summary>The front matter opening <paramref name="source"/>, or null when it has none.</summary>
    public static FrontMatterLayout? Of(string source)
    {
        if (!source.StartsWith("---", StringComparison.Ordinal)) return null;
        var lines = source.Split('\n');
        if (lines[0].TrimEnd() != "---") return null;
        var close = Array.FindIndex(lines, 1, l => l.TrimEnd() is "---" or "...");
        if (close < 0) return null;
        return new FrontMatterLayout(string.Join('\n', lines[1..close].Select(l => l.TrimEnd('\r'))))
        {
            Source = new SourceRange(new SourcePosition(1, 1), new SourcePosition(close + 1, 3)),
        };
    }

    public Control Render(AvaloniaRenderTheme theme, bool dark)
    {
        // The source editor's colour for a macro, and the app's muted text.
        var key = Brush.Parse(dark ? "#86AEDB" : "#3E6C9E");
        var muted = Brush.Parse(dark ? "#B2ABA4" : "#6B6761");
        var code = new TextBlock { FontFamily = theme.MonospaceFont, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent };
        var lines = Text.Split('\n');
        var blockText = -1; // the indent of the key whose | or > text we are in
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) code.Inlines!.Add(new LineBreak());
            var line = lines[i];
            var sourceLine = i + 2; // below the opening ---
            var at = 0;
            void Add(int length, IBrush? colour)
            {
                if (length == 0) return;
                var run = new Run(line.Substring(at, length));
                if (colour is not null) run.Foreground = colour;
                // Its place in the source: a click puts the caret there.
                AvaloniaRenderer.SetSourceRange(run, new SourceRange(
                    new SourcePosition(sourceLine, at + 1), new SourcePosition(sourceLine, at + length)));
                code.Inlines!.Add(run);
                at += length;
            }

            var indent = line.Length - line.TrimStart().Length;
            if (blockText >= 0 && (indent > blockText || indent == line.Length))
            {
                Add(line.Length, null);
                continue;
            }
            blockText = -1;
            if (line.AsSpan(indent).StartsWith("#"))
                Add(line.Length, muted);
            else if (KeyLine().Match(line) is { Success: true } m)
            {
                Add(m.Groups["dash"].Length, muted);
                Add(m.Groups["key"].Length, key);
                Add(m.Groups["colon"].Length, muted);
                if (BlockText().IsMatch(line.AsSpan(at))) blockText = indent;
            }
            else
                Add(Dash().Match(line).Length, muted);
            Add(line.Length - at, null);
        }
        return new Border
        {
            Background = theme.CodeBlockBackground,
            BorderBrush = theme.TableBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 12),
            Child = code,
        };
    }

    // ponytail: line by line, not a YAML parser: a flow map's keys ({a: 1}) and comments after a value stay plain.
    [GeneratedRegex("""^(?<dash>\s*(?:-\s+)*)(?<key>"[^"]*"|'[^']*'|[^\s"'#\-\[{][^:]*?)(?<colon>\s*:)(?=\s|$)""")]
    private static partial Regex KeyLine();

    [GeneratedRegex(@"^\s*-(?=\s|$)")]
    private static partial Regex Dash();

    [GeneratedRegex(@"^\s*[|>][-+\d]*\s*$")]
    private static partial Regex BlockText();
}
