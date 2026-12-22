using System.Globalization;
using System.Text.RegularExpressions;

using Ascolotl.Core.Resources;
using Ascolotl.Core.Services;

namespace Ascolotl.Core.Models;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>Where a problem comes from: the parser, the spell check, or the document checks.</summary>
public enum DiagnosticCategory
{
    Syntax,
    Spelling,
    Lint,
}

/// <summary>
/// A parser diagnostic (from <c>ParseResult.Diagnostics</c>) translated into
/// editor coordinates for display. <see cref="Line"/> is 0-based; it is
/// <c>-1</c> when the diagnostic has no editor representation — either it has
/// no source range, or it originates inside an <c>include::</c>d file. For the
/// latter, <see cref="SourceFile"/>/<see cref="SourceFileLine"/> carry that
/// file's name and the 1-based line within it, so the status bar can still say
/// <c>where</c> the problem is even though it can't be squiggled in the editor.
/// </summary>
public sealed record DocumentDiagnostic(
    int Line,
    int StartColumn,
    int EndColumn,
    DiagnosticSeverity Severity,
    string Message,
    string? SourceFile = null,
    int SourceFileLine = 0,
    DiagnosticCategory Category = DiagnosticCategory.Syntax)
{
    /// <summary>True when the diagnostic can't be anchored to an editor line.</summary>
    public bool IsUnanchored => Line < 0;

    /// <summary>The full path of the included file the problem is in; null when it is in the document itself.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Its place can be shown: a line of the document, or of an included file.</summary>
    public bool CanShow => !IsUnanchored || SourcePath is not null;

    /// <summary>What the problem says, in the interface language: the parser speaks English.</summary>
    public string Text => Category == DiagnosticCategory.Syntax ? ParserMessages.Text(Message) : Message;

    /// <summary>An incomplete table row reported after a row span of the same table that runs
    /// past its end: the cells it lacks are counted wrong until the span is fixed.</summary>
    public bool FollowsLongSpan { get; init; }

    /// <summary>A misspelled word: its own category, not counted with the parser's errors and warnings.</summary>
    public bool IsSpelling => Category == DiagnosticCategory.Spelling;

    public bool IsError => !IsSpelling && Severity == DiagnosticSeverity.Error;
    public bool IsWarning => !IsSpelling && Severity == DiagnosticSeverity.Warning;

    /// <summary>A severity the parser left unclassified: listed, never counted as an error or warning.</summary>
    public bool IsInfo => !IsSpelling && Severity == DiagnosticSeverity.Info;

    /// <summary>What a screen reader says for the row: severity, message and where.</summary>
    public string AccessibleName => Location.Length > 0
        ? $"{SeverityName}: {Text} ({Location})"
        : $"{SeverityName}: {Text}";

    private string SeverityName => IsSpelling ? Strings.SeveritySpelling : Severity switch
    {
        DiagnosticSeverity.Error => Strings.SeverityError,
        DiagnosticSeverity.Warning => Strings.SeverityWarning,
        _ => Strings.SeverityInfo,
    };

    /// <summary>Where the problems list points: the 1-based editor line, or
    /// <c>file:line</c> for a problem inside an include; empty when the problem
    /// has no source location at all.</summary>
    public string Location => !IsUnanchored
        ? (Line + 1).ToString(CultureInfo.InvariantCulture)
        : SourceFile is { } file ? $"{file}:{SourceFileLine}" : "";

    /// <summary>The row's tooltip: the message, and the actionable hint when there is one.</summary>
    public string Tooltip => Hint is { Length: > 0 } hint ? $"{Text}\n{hint}" : Text;

    // AdocNet's malformed-table warning carries the cell deficit in its prose,
    // e.g. "...expected 6 cell(s) but found 1...". We parse those two numbers to
    // turn the diagnostic into a concrete edit the user can act on.
    public static readonly Regex IncompleteRowCells =
        new(@"expected (\d+) cell\(s\) but found (\d+)"); // few matches: compiling it costs more, at startup

    /// <summary>AdocNet's warning for a row span that runs past the end of its table, with the rows it spans and the rows it runs past.</summary>
    public static readonly Regex SpanPastTheEnd = new(@"^A cell spans (\d+) rows, .* runs (\d+) row\(s\) past the end$");

    private sealed class HintCache
    {
        public string? Hint;
        public bool Computed;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DocumentDiagnostic, HintCache> HintCacheByDiagnostic = new();

    /// <summary>
    /// A plain-English, actionable suggestion derived from the raw parser
    /// message, or <c>null</c> when we have no specific advice to add. Today it
    /// covers the malformed-table "incomplete row" warning, translating the
    /// reported cell deficit into the exact edit (how many cells to add).
    /// </summary>
    public string? Hint
    {
        get
        {
            var cache = HintCacheByDiagnostic.GetValue(this, _ => new HintCache());
            if (cache.Computed) return cache.Hint;
            cache.Computed = true;

            if (SpanPastTheEnd.Match(Message) is { Success: true } span)
                return cache.Hint = string.Format(Strings.HintRowSpanPastEnd, $".{span.Groups[1].Value}+");

            var m = IncompleteRowCells.Match(Message);
            if (!m.Success) return cache.Hint = Category == DiagnosticCategory.Syntax ? ParserMessages.Hint(Message) : null;
            if (FollowsLongSpan) return cache.Hint = Strings.HintFixSpanFirst;

            var expected = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var found = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var deficit = expected - found;
            if (deficit <= 0) return cache.Hint;

            cache.Hint = string.Format(deficit == 1 ? Strings.HintRowMissingOneCell : Strings.HintRowMissingCells,
                found, expected, deficit);
            return cache.Hint;
        }
    }
}
