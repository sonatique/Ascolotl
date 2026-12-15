using AdocNet;
using AdocNet.Ast;

namespace Ascolotl.Core.Services;

/// <summary>A Markdown file's YAML front matter, which the parser keeps as attributes and the preview shows as a block.</summary>
public static class FrontMatter
{
    /// <summary>The front matter as a YAML block over its source lines, or null when the text has none.</summary>
    public static DelimitedBlockNode? Block(string source)
    {
        var lines = source.Split('\n');
        if (lines[0].TrimEnd() != "---") return null;
        for (var i = 1; i < lines.Length; i++)
        {
            var fence = lines[i].TrimEnd();
            if (fence is not ("---" or "...")) continue;
            return new DelimitedBlockNode
            {
                BlockKind = DelimitedBlockKind.Source,
                Language = "yaml",
                Content = string.Join('\n', lines[1..i].Select(l => l.TrimEnd('\r'))),
                Substitutions = SubstitutionKind.Verbatim,
                Source = new SourceRange(new SourcePosition(1, 1), new SourcePosition(i + 1, fence.Length)),
            };
        }
        return null;
    }
}
