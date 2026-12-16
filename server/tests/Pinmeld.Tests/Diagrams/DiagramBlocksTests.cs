using Pinmeld.Api.Features.Diagrams;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Diagrams;

public sealed class DiagramBlocksTests
{
    [Fact]
    public void Finds_closed_mermaid_blocks_with_the_line_their_text_starts_on()
    {
        var blocks = DiagramBlocks.Find("# Plan\n\n```mermaid\nflowchart LR\n  A --> B\n```\n\nText\n\n~~~Mermaid\nsequenceDiagram\n~~~\n");
        Assert.Equal(2, blocks.Count);
        Assert.Equal(new DiagramBlock(1, 4, "flowchart LR\n  A --> B\n"), blocks[0]);
        Assert.Equal(new DiagramBlock(2, 11, "sequenceDiagram\n"), blocks[1]);
    }

    [Theory]
    [InlineData("```mermaid\nflowchart LR")]
    [InlineData("```js\nlet a\n```")]
    [InlineData("````md\n```mermaid\ngraph TD\n```\n````")]
    public void Skips_unclosed_blocks_other_code_and_mermaid_inside_other_code(string markdown) =>
        Assert.Empty(DiagramBlocks.Find(markdown));

    [Fact]
    public void Closes_on_a_fence_at_least_as_long_with_the_same_character()
    {
        Assert.Equal("graph TD\n```\nA-->B\n", Assert.Single(DiagramBlocks.Find("````mermaid\ngraph TD\n```\nA-->B\n````")).Source);
        Assert.Single(DiagramBlocks.Find("```mermaid\r\ngraph TD\r\n```"));
    }
}

/// <summary>The diagram check's engine (V8), with small scripts standing in for mermaid's parser.</summary>
public sealed class DiagramServiceTests : IDisposable
{
    // Like the real script: a JSON list of diagrams in, a promise of a JSON list of problems out. LOOP never finishes,
    // GREEDY exceeds the checked heap without reaching V8's process-fatal limit, and BROKEN can't be drawn on line 2.
    private const string Script = """
        globalThis.pinmeldCheckDiagrams = async (json) => {
          const results = [];
          for (const s of JSON.parse(json)) {
            if (s === "LOOP") for (;;) {}
            if (s === "GREEDY") {
              const keep = [];
              for (let i = 0; i < 128; i++) keep.push(new Array(100000).fill(i));
              for (;;) {}
            }
            results.push(s.includes("BROKEN") ? { line: 2, message: "didn't expect \"BROKEN\" here", detail: "Parse error" } : null);
          }
          return JSON.stringify(results);
        };
        """;

    private readonly string dir = Directory.CreateTempSubdirectory("pinmeld-diagrams-").FullName;

    private Pinmeld.Api.Features.Diagrams.DiagramService Create(string? script = Script, int idleSeconds = 180)
    {
        var path = Path.Combine(dir, "diagram-check.js");
        if (script is not null)
        {
            File.WriteAllText(path, script);
        }

        var options = Microsoft.Extensions.Options.Options.Create(new DiagramOptions
        {
            ScriptPath = path, MaxHeapMegabytes = 32, TimeoutSeconds = 2, IdleSeconds = idleSeconds,
        });
        return new Pinmeld.Api.Features.Diagrams.DiagramService(options, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<Pinmeld.Api.Features.Diagrams.DiagramService>.Instance);
    }

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public async Task Checks_diagrams_and_reads_problems()
    {
        using var service = Create();
        Assert.True(service.IsAvailable);
        var results = await service.CheckAsync(["graph TD\n A-->B", "flowchart LR\n BROKEN"], CancellationToken.None);
        Assert.Null(results[0]);
        Assert.Equal(new DiagramProblem(2, "didn't expect \"BROKEN\" here", "Parse error"), results[1]);
        Assert.Empty(await service.CheckAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task Gives_up_on_a_check_that_never_ends_or_fills_the_heap_then_starts_afresh()
    {
        using var service = Create();
        var stuck = await Assert.ThrowsAsync<DiagramCheckUnavailableException>(() => service.CheckAsync(["LOOP"], CancellationToken.None));
        Assert.Contains("longer than 2 seconds", stuck.Message, StringComparison.Ordinal);
        Assert.False(service.IsLoaded);
        Assert.Null(Assert.Single(await service.CheckAsync(["graph TD"], CancellationToken.None)));

        await Assert.ThrowsAsync<DiagramCheckUnavailableException>(() => service.CheckAsync(["GREEDY"], CancellationToken.None));
        Assert.False(service.IsLoaded);
        Assert.NotNull(Assert.Single(await service.CheckAsync(["BROKEN"], CancellationToken.None)));
    }

    [Fact]
    public async Task Is_unavailable_without_its_script_or_with_a_broken_one()
    {
        using (var missing = Create(script: null))
        {
            Assert.False(missing.IsAvailable);
            await Assert.ThrowsAsync<DiagramCheckUnavailableException>(() => missing.CheckAsync(["graph TD"], CancellationToken.None));
        }

        using var broken = Create("this isn't JavaScript (");
        await Assert.ThrowsAsync<DiagramCheckUnavailableException>(() => broken.CheckAsync(["graph TD"], CancellationToken.None));
        using var wrong = Create("globalThis.pinmeldCheckDiagrams = async () => '[]';");
        await Assert.ThrowsAsync<DiagramCheckUnavailableException>(() => wrong.CheckAsync(["graph TD"], CancellationToken.None));
    }

    [Fact]
    public async Task Closes_the_engine_when_idle()
    {
        using var service = Create(idleSeconds: 1);
        await service.CheckAsync(["graph TD"], CancellationToken.None);
        Assert.True(service.IsLoaded);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (service.IsLoaded && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.False(service.IsLoaded);
        Assert.Null(Assert.Single(await service.CheckAsync(["graph TD"], CancellationToken.None)));
    }

    /// <summary>The real parser, when it's been built (client/apps/diagrams); CI tests the server before building it.</summary>
    [Fact]
    public async Task Mermaids_parser_finds_real_mistakes()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "DiagramCheck", "diagram-check.js");
        if (!File.Exists(script))
        {
            return;
        }

        var options = Microsoft.Extensions.Options.Options.Create(new DiagramOptions { ScriptPath = script });
        using var service = new Pinmeld.Api.Features.Diagrams.DiagramService(options, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<Pinmeld.Api.Features.Diagrams.DiagramService>.Instance);
        var results = await service.CheckAsync(
            ["flowchart LR\n  A --> B", "flowchart LR\n  A[Start --> B", "pie title Pets\n  \"Dogs\": 3", "sequenceDiagram\n  Alice->>: hi", "nonsense"],
            CancellationToken.None);
        Assert.Null(results[0]);
        Assert.Equal(2, results[1]?.Line);
        Assert.Null(results[2]);
        Assert.Equal(2, results[3]?.Line);
        Assert.Equal(1, results[4]?.Line);
    }
}
