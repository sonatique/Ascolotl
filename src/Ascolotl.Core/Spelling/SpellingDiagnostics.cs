using System.Globalization;

using Ascolotl.Core.Models;

namespace Ascolotl.Core.Spelling;

/// <summary>The document's misspelled words as problems-panel rows, in source order.</summary>
public static class SpellingDiagnostics
{
    /// <summary>The document's language (its <c>:lang:</c>), else the interface's.</summary>
    public static string Language(string document, bool markdown) =>
        Speller.DocumentLanguage(document, markdown) ?? CultureInfo.CurrentUICulture.Name;

    /// <summary>Every prose word the speller doesn't know, the code left out. Empty when
    /// there is no dictionary for <paramref name="language"/>.</summary>
    public static List<DocumentDiagnostic> Find(string text, bool markdown, string language, CancellationToken ct = default)
    {
        var words = SpellingWords.FindCached(text, markdown);
        if (words.Count == 0 || Speller.For(language) is not { } speller) return [];

        var found = new List<DocumentDiagnostic>();
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        var knownLookup = known.GetAlternateLookup<ReadOnlySpan<char>>();
        var (line, lineStart, scanned) = (0, 0, 0);
        foreach (var (start, length) in words)
        {
            ct.ThrowIfCancellationRequested();

            // The words come in source order: count the lines once, on the way past.
            while (scanned < start)
            {
                if (text[scanned] == '\n')
                {
                    line++;
                    lineStart = scanned + 1;
                }
                scanned++;
            }

            var span = text.AsSpan(start, length);
            if (!knownLookup.TryGetValue(span, out var isKnown))
            {
                isKnown = speller.IsKnown(span.ToString());
                knownLookup[span] = isKnown;
            }
            if (isKnown) continue;
            found.Add(new DocumentDiagnostic(
                line, start - lineStart + 1, start + length - lineStart + 1,
                DiagnosticSeverity.Warning, span.ToString(), Category: DiagnosticCategory.Spelling));
        }
        return found;
    }
}
