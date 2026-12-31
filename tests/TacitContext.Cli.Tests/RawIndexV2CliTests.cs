using System.Text.Json.Nodes;
using TacitContext.Core.Configuration;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class RawIndexV2CliTests : IAsyncDisposable
{
    private readonly CliHarness _cli = new();

    public ValueTask DisposeAsync() => _cli.DisposeAsync();

    [Fact]
    public async Task Short_ids_tool_inline_and_short_clear_work_end_to_end_via_cli()
    {
        await _cli.InitAsync();

        const string localId = "workstation/claude/2026-12/p2-tools";
        const string remoteId = "other-box/claude/2026-12/p2-remote";

        var lines = new List<string>
        {
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Tool burst test","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Apply fifteen edits."}""",
        };
        for (var i = 1; i <= 15; i++)
            lines.Add($$"""{"ts":"2026-12-10T09:00:{{i:00}}Z","role":"tool","summary":"Edit: src/patch-{{i:00}}.cs"}""");
        lines.Add("""{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Done applying patches."}""");

        CliHarness.CommitAll(_cli.Raw,
            (localId + ".jsonl", string.Join('\n', lines) + "\n"),
            (remoteId + ".jsonl", """
                {"ts":"2026-12-11T09:00:00Z","role":"user","text":"Remote box task"}
                {"ts":"2026-12-11T09:01:00Z","role":"assistant","text":"Finished remote box task."}
                """));
        await _cli.StartServiceAsync();

        var localShort = ContentHash.Of(localId)[..8];
        var remoteShort = ContentHash.Of(remoteId)[..8];

        // raw find recalls 10th tool and displays "Tool: ..." inline + shortId in both text and --json.
        var findText = await _cli.RunAsync("raw", "find", "patch-10");
        Assert.Equal(0, findText.ExitCode);
        Assert.Contains($"raw:{localShort}#L2-18", findText.Stdout, StringComparison.Ordinal);
        Assert.Contains("workstation/claude", findText.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Tool: Edit: src/patch-10.cs", findText.Stdout, StringComparison.Ordinal);

        var findJson = await _cli.RunAsync("raw", "find", "patch-10", "--json");
        Assert.Equal(0, findJson.ExitCode);
        var hitNode = JsonNode.Parse(findJson.Stdout)!["items"]![0]!;
        Assert.Equal(localId, hitNode["source"]!.GetValue<string>());
        Assert.Equal(localShort, hitNode["shortId"]!.GetValue<string>());
        Assert.Equal("Edit: src/patch-10.cs", hitNode["matchedTool"]!.GetValue<string>());

        // raw locate accepts short handle (raw:<hash8> and bare <hash8>) and pins the exact matching tool line (#L12-12).
        var sessionFind = await _cli.RunAsync("raw", "locate", $"raw:{localShort}", "patch-10");
        Assert.Equal(0, sessionFind.ExitCode);
        Assert.Contains($"raw:{localShort}#L12-12", sessionFind.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Match: [1 tool]", sessionFind.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Tool: Edit: src/patch-10.cs", sessionFind.Stdout, StringComparison.Ordinal);

        // raw show accepts short handle with #L range and prints dual-track header (shortId + canonical id).
        var showRange = await _cli.RunAsync("raw", "show", $"raw:{localShort}#L2-2");
        Assert.Equal(0, showRange.ExitCode);
        Assert.Contains($"raw:{localShort}  ({localId})  lines 2-2 of 18", showRange.Stdout, StringComparison.Ordinal);

        var showOutline = await _cli.RunAsync("raw", "outline", localShort);
        Assert.Equal(0, showOutline.ExitCode);
        Assert.Contains($"raw:{localShort}  ({localId})", showOutline.Stdout, StringComparison.Ordinal);

        // raw clear via short id refuses remote machine and deletes local machine.
        var clearRemote = await _cli.RunAsync("raw", "clear", $"raw:{remoteShort}", "--yes");
        Assert.Equal(1, clearRemote.ExitCode);
        Assert.Contains("Cannot clear transcripts from machine", clearRemote.Stderr, StringComparison.Ordinal);

        var clearLocal = await _cli.RunAsync("raw", "clear", localShort, "--yes");
        Assert.Equal(0, clearLocal.ExitCode);
        Assert.Contains("Cleared 1 transcript (session).", clearLocal.Stdout, StringComparison.Ordinal);
    }
}
