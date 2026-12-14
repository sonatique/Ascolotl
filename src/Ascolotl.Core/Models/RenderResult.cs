using AdocNet;
using AdocNet.Ast;
using AdocNet.Parser;

namespace Ascolotl.Core.Models;

/// <summary>The outcome of one render. The parse is the only copy the result holds:
/// the document, its line origins and its diagnostics all come from it.</summary>
public sealed class RenderResult
{
    public bool IsSuccess => ErrorSummary is null;

    /// <summary>The parse the preview draws from, for everything that reads it: the
    /// document, the editor line of each parsed line, and the checks' ids and links.</summary>
    public ParseResult? Parsed { get; }

    public DocumentNode? Document => Parsed?.Document;

    /// <summary>Per-line provenance for the parsed document (AdocNet 1.0.13,
    /// #46): index = post-include-expansion line, value = origin file + line,
    /// with <c>IsSynthetic</c> marking content pulled in from includes.</summary>
    public IReadOnlyList<LineOrigin>? LineOrigins => Parsed?.LineOrigins;

    /// <summary>Parser diagnostics (warnings/errors) for the document, in AST
    /// coordinates. Mapped to editor lines by <see cref="Services.DiagnosticMapper"/>.</summary>
    public IReadOnlyList<Diagnostic>? Diagnostics => Parsed?.Diagnostics;

    public string? ErrorSummary { get; }

    /// <summary>Diagram blocks still drawn as code because their image is not made yet.</summary>
    public int PendingDiagrams { get; private init; }

    private RenderResult(ParseResult? parsed, string? errorSummary)
    {
        Parsed = parsed;
        ErrorSummary = errorSummary;
    }

    public static RenderResult Success(ParseResult? parsed = null, int pendingDiagrams = 0)
        => new(parsed, null) { PendingDiagrams = pendingDiagrams };

    public static RenderResult Failure(string errorSummary)
        => new(null, errorSummary);
}
