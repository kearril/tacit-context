using TacitContext.Core.Search;
using TacitContext.Core.Service;

namespace TacitContext.Core.Tests;

public sealed class ContextGraphTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tacit-graph-tests", Guid.NewGuid().ToString("N"));
    private readonly SearchIndex _index;
    private readonly ContextReads _reads;

    public ContextGraphTests()
    {
        var context = Path.Combine(_root, "context");
        var raw = Path.Combine(_root, "raw");
        Directory.CreateDirectory(context);
        Directory.CreateDirectory(raw);
        _index = new SearchIndex(Path.Combine(_root, "search.db"), context, raw, embeddingModel: null);
        _reads = new ContextReads(context, raw, "dev-box", [], _index);
    }

    public void Dispose()
    {
        _index.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Empty_context_returns_empty_graph()
    {
        var graph = _reads.Graph();

        Assert.Empty(graph.Nodes);
        Assert.Empty(graph.Edges);
    }

    [Fact]
    public void Graph_collects_workstreams_pages_and_filters_self_loops_and_dangling_links()
    {
        WriteContext("workstreams/my-app.md", """
            ---
            status: active
            summary: Shipping the refreshed interface.
            ---

            ## State
            Depends on [[design-tokens]] and [[missing-page]], plus [[design-tokens]] again.

            ## Log
            - 2026-11-01 (dev-box): Started exploration.
            - 2026-11-04 (dev-box): Completed prototype.
            """);

        WriteContext("workstreams/api-v2.md", """
            ---
            status: paused
            summary: Waiting on protocol freeze.
            ---

            ## State
            Paused for now.
            """);

        WriteContext("pages/design-tokens.md", """
            ---
            title: Design Tokens
            summary: Light and dark glass palette.
            updated: 2026-11-03
            ---

            References [[graph-notes]], itself [[design-tokens]], and [[nonexistent]].
            """);

        WriteContext("pages/graph-notes.md", """
            ---
            title: Graph Notes
            summary: Force layout choices.
            updated: 2026-11-02
            ---

            Links back to [[design-tokens]].
            """);

        WriteContext("pages/orphan-note.md", """
            ---
            title: Orphan Note
            summary: Unlinked reference.
            ---

            Standalone note.
            """);

        var graph = _reads.Graph();

        Assert.Equal(
            ["ws:my-app", "ws:api-v2", "page:design-tokens", "page:graph-notes", "page:orphan-note"],
            graph.Nodes.Select(n => n.Id));

        var myApp = graph.Nodes[0];
        Assert.Equal("workstream", myApp.Kind);
        Assert.Equal("my-app", myApp.Slug);
        Assert.Equal("active", myApp.Status);
        Assert.Equal(new DateOnly(2026, 11, 4), myApp.Updated);

        var apiV2 = graph.Nodes[1];
        Assert.Equal("paused", apiV2.Status);
        Assert.Null(apiV2.Updated);

        var tokens = graph.Nodes[2];
        Assert.Equal("page", tokens.Kind);
        Assert.Equal("Design Tokens", tokens.Title);
        Assert.Null(tokens.Status);
        Assert.Equal(new DateOnly(2026, 11, 3), tokens.Updated);

        Assert.Equal(
            [
                new GraphEdge("page:design-tokens", "page:graph-notes"),
                new GraphEdge("page:graph-notes", "page:design-tokens"),
                new GraphEdge("ws:my-app", "page:design-tokens"),
            ],
            graph.Edges);
    }

    [Fact]
    public void Graph_includes_indexed_raw_sessions_and_links_project_matching_workstreams()
    {
        WriteContext("workstreams/my-app.md", """
            ---
            status: active
            summary: Primary application workstream.
            ---

            ## State
            Building features.
            """);

        WriteRaw("dev-box/claude/2026-11/s1.jsonl", """
            {"ts":"2026-11-05T09:00:00Z","role":"meta","title":"Refine 3D starfield","cwd":"/workspace/My-App"}
            {"ts":"2026-11-05T09:01:00Z","role":"user","text":"Let's switch to a 3D constellation view."}
            {"ts":"2026-11-05T09:02:00Z","role":"assistant","text":"On it."}
            """);

        WriteRaw("dev-box/codex/2026-11/s2.jsonl", """
            {"ts":"2026-11-04T14:00:00Z","role":"meta","title":"Standalone infra check","cwd":"/workspace/other-repo"}
            {"ts":"2026-11-04T14:01:00Z","role":"user","text":"Check logs."}
            """);

        _index.SyncAll();

        var graph = _reads.Graph();

        var rawMatched = Assert.Single(graph.Nodes, n => n.Id == "raw:dev-box/claude/2026-11/s1");
        Assert.Equal("raw", rawMatched.Kind);
        Assert.Equal("dev-box/claude/2026-11/s1", rawMatched.Slug);
        Assert.Equal("Refine 3D starfield", rawMatched.Title);
        Assert.Equal("/workspace/My-App", rawMatched.Summary);
        Assert.Equal("claude", rawMatched.Client);
        Assert.Equal(3, rawMatched.Entries);
        Assert.Equal(new DateOnly(2026, 11, 5), rawMatched.Updated);

        var rawUnmatched = Assert.Single(graph.Nodes, n => n.Id == "raw:dev-box/codex/2026-11/s2");
        Assert.Equal("codex", rawUnmatched.Client);
        Assert.Equal(2, rawUnmatched.Entries);

        Assert.Contains(new GraphEdge("ws:my-app", "raw:dev-box/claude/2026-11/s1"), graph.Edges);
        Assert.DoesNotContain(graph.Edges, e => e.Target == "raw:dev-box/codex/2026-11/s2");
    }

    private void WriteContext(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, "context", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private void WriteRaw(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, "raw", relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }
}
