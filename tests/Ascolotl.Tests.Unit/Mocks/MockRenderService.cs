using AdocNet;
using AdocNet.Parser;
using Ascolotl.Core.Models;
using Ascolotl.Core.Services;

namespace Ascolotl.Tests.Unit.Mocks;

public sealed class MockRenderService : IRenderService
{
    /// <summary>Explicit result to return; when null, a realistic result is
    /// derived from the source (real parse → Document + LineOrigins) so
    /// AST-dependent features like the outline behave as in production.</summary>
    public RenderResult? NextResult { get; set; }

    public int RenderCalled { get; set; }
    public string? LastSource { get; private set; }

    public bool LastStandalone { get; private set; }

    public bool LastMarkdown { get; private set; }

    /// <summary>A render asked for from now on ends only after this.</summary>
    public Task Held { get; set; } = Task.CompletedTask;

    public async Task<RenderResult> RenderAsync(string source, string? basePath, bool markdown, bool standalone, CancellationToken cancellationToken,
        string? projectFolder = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RenderCalled++;
        LastSource = source;
        LastStandalone = standalone;
        LastMarkdown = markdown;
        await Held;

        if (NextResult is not null)
            return NextResult;

        var parsed = markdown ? DocumentParser.Parse(source, markdown: true, basePath) : AdocParser.Parse(source, new ParseOptions { BaseDirectory = basePath });
        return RenderResult.Success(parsed);
    }
}
