using AdocNet.Ast;
using AdocNet.Parser;
using Ascolotl.Core.Models;

namespace Ascolotl.Core.Services;

/// <summary>
/// In-process AsciiDoc parse for the live preview, backed by AdocNet. The
/// preview draws the parsed document itself, so no HTML is produced here.
/// </summary>
public sealed class AdocRenderService : IRenderService
{
    /// <summary>The attributes the app sets from outside the document, for the parser and the document check alike.</summary>
    public static IReadOnlyDictionary<string, string> Attributes(bool standalone) =>
        standalone ? new Dictionary<string, string> { ["toc"] = "auto" } : new Dictionary<string, string>();

    public Task<RenderResult> RenderAsync(string source, string? basePath, bool markdown, bool standalone, CancellationToken cancellationToken,
        string? projectFolder = null)
    {
        // Render is CPU-bound, fully synchronous in AdocNet, and typically
        // completes in 1–70ms on real-world docs. Offload to a worker so the
        // UI thread doesn't block on the parse for very large documents.
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var parsed = DocumentParser.Parse(source, markdown, basePath, Attributes(standalone), projectFolder);

                // When the toggle is off, drop the table of contents even if the
                // document's own header set `:toc:` — AdocNet honours the
                // document attribute over the API one, so the only reliable way
                // to suppress it is to remove the TocNode from the AST. The
                // preview, HTML and PDF all build from this AST, so this keeps
                // them consistent. (The document title is handled separately by
                // each renderer, since DocumentLayout.Title is always populated.)
                if (!standalone)
                {
                    for (var i = parsed.Document.Children.Count - 1; i >= 0; i--)
                    {
                        if (parsed.Document.Children[i] is TocNode)
                            parsed.Document.RemoveChildAt(i);
                    }
                }

                if (markdown && FrontMatter.Block(source) is { } frontMatter)
                    parsed.Document.InsertChild(0, frontMatter);

                // Diagrams already drawn become images; the caller has the others drawn.
                var pending = Diagrams.Pass?.Apply(parsed.Document) ?? 0;

                return RenderResult.Success(parsed, pending);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return RenderResult.Failure(ex.Message);
            }
        }, cancellationToken);
    }
}
