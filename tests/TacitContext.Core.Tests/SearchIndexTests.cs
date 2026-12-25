using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class SearchIndexTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly List<SearchIndex> _indexes = [];

    public void Dispose()
    {
        foreach (var index in _indexes)
            index.Dispose();
        _home.Dispose();
    }

    private string Context => _home.PathFor("context");
    private string Raw => _home.PathFor("raw");
    private string Database => _home.PathFor("cache/index.db");

    private SearchIndex Open(string model = "stub-embed")
    {
        var index = new SearchIndex(Database, Context, Raw, model);
        _indexes.Add(index);
        return index;
    }

    private void Page(string slug, string text)
    {
        Directory.CreateDirectory(Path.Combine(Context, "pages"));
        File.WriteAllText(Path.Combine(Context, "pages", slug + ".md"), text);
    }

    private void Transcript(string id, params (string Role, string Text)[] turns)
    {
        var path = Path.Combine(Raw, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(turns.Select(turn => turn.Role == "tool"
            ? $$"""{"ts":"2026-10-30T09:00:00.000Z","role":"tool","summary":"{{turn.Text}}"}""" + "\n"
            : $$"""{"ts":"2026-10-30T09:00:00.000Z","role":"{{turn.Role}}","text":"{{turn.Text}}"}""" + "\n")));
    }

    // A deterministic stand-in for the embedding model: each word adds to one of 64 buckets.
    private static Task<float[][]?> StubEmbed(IReadOnlyList<string> texts, CancellationToken _) =>
        Task.FromResult<float[][]?>(texts.Select(text =>
        {
            var vector = new float[64];
            foreach (var word in text.ToLowerInvariant().Split([' ', '\n', '.', ',', ':'], StringSplitOptions.RemoveEmptyEntries))
                vector[(word.GetHashCode(StringComparison.Ordinal) & 0x7fffffff) % 64] += 1;
            return vector;
        }).ToArray());

    private static float[] Embed(string text) => StubEmbed([text], CancellationToken.None).Result![0];

    private static string Header(string title, string summary = "Short summary", string? updated = "2026-11-01") =>
        updated is null
            ? $"---\ntitle: {title}\nsummary: {summary}\n---\n"
            : $"---\ntitle: {title}\nsummary: {summary}\nupdated: {updated}\n---\n";

    [Fact]
    public void Short_page_is_one_chunk_and_a_long_one_is_cut_at_sections_with_exact_file_line_ranges()
    {
        var longSection = string.Join("\n\n", Enumerable.Range(1, 30).Select(n => $"Paragraph {n} about cache eviction and memory limits, word{n}."));
        Page("short", Header("Short page") + "\n## Decision\nUse Valkey.\n");
        Page("long", Header("Long page") + "\nIntro line.\n\n## Background\n" + new string('b', 800) + "\n\n## Details\n" + longSection + "\n\n## Tail\nTail marker line.\n");
        var index = Open();

        index.SyncAll();

        var shortHit = Assert.Single(index.Search(Layers.Page, "Valkey", null));
        Assert.Equal("## Decision\nUse Valkey.", shortHit.Text);
        // Lines: 1 ---, 2 title, 3 summary, 4 updated, 5 ---, 6 blank, 7 ## Decision, 8 Use Valkey.
        Assert.Equal((7, 8), (shortHit.LineFrom, shortHit.LineTo));

        var chunks = Enumerable.Range(1, 30).Select(n => index.Search(Layers.Page, $"word{n}", null).Single()).ToList();
        Assert.All(chunks, hit => Assert.True(hit.Text.Length <= 1500, $"{hit.Text.Length} chars"));
        Assert.True(chunks.Select(hit => hit.Ordinal).Distinct().Count() > 1);
        var intro = index.Search(Layers.Page, "Intro", null).Single();
        Assert.StartsWith("Intro line.", intro.Text, StringComparison.Ordinal);
        Assert.Equal((7, 7), (intro.LineFrom, intro.LineTo));
        var tail = index.Search(Layers.Page, "Tail marker", null).Single();
        Assert.StartsWith("## Tail", tail.Text, StringComparison.Ordinal);
        Assert.True(tail.LineFrom > 60, $"Expected tail LineFrom > 60, got {tail.LineFrom}");
        Assert.Equal(tail.LineFrom + 1, tail.LineTo);
    }

    [Fact]
    public async Task Page_summary_is_indexed_for_both_full_text_and_vector_search()
    {
        Page("tls", Header("Reverse Proxy TLS", summary: "Automatic ACME wildcard certificate renewal") + "\nConfigured on the gateway.\n");
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);

        Assert.Equal("tls", Assert.Single(index.Search(Layers.Page, "ACME wildcard", null)).Source);
        var byVector = index.Search(Layers.Page, "zzz", Embed("Reverse Proxy TLS\nAutomatic ACME wildcard certificate renewal\nConfigured on the gateway."));
        Assert.Equal("tls", Assert.Single(byVector).Source);
    }

    [Fact]
    public void Transcript_is_cut_into_turn_windows_with_folded_tools_and_dialogue_only_overlap()
    {
        var turns = Enumerable.Range(1, 12).Select(n => (n % 2 == 1 ? "user" : "assistant", $"turn{n} " + new string('x', 200))).ToList();
        turns.Insert(5, ("tool", "Bash: make build"));
        Transcript("workstation/claude/2026-10/s1", [.. turns]);
        var index = Open();

        index.SyncAll();

        var first = index.Search(Layers.Raw, "turn2", null).Single();
        Assert.Equal("workstation/claude/2026-10/s1", first.Source);
        // Exchange-aware packing keeps complete exchanges intact (turns 1-4 in chunk 0; turn 5 + tool + turn 6 in chunk 1).
        Assert.Equal((1, 4), (first.LineFrom, first.LineTo));
        Assert.StartsWith("user: turn1 ", first.Text, StringComparison.Ordinal);
        // Tool summary is searchable via FTS5 even though chunks.text folds it to [1 tool].
        var toolHits = index.Search(Layers.Raw, "make build", null);
        Assert.Single(toolHits);
        Assert.Equal((5, 9), (toolHits[0].LineFrom, toolHits[0].LineTo));
        Assert.Contains("[1 tool]", toolHits[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("make build", toolHits[0].Text, StringComparison.Ordinal);
        Assert.All(index.Search(Layers.Raw, "xxxx", null, candidates: 100), hit => Assert.True(hit.Text.Length <= 1600));
    }

    [Fact]
    public void Transcript_three_way_chunking_eliminates_pure_tool_chunks_keeps_embed_pure_and_caps_fts_tools()
    {
        var path = Path.Combine(Raw, "workstation/claude/2026-11/tools-heavy.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = new List<string>
        {
            """{"ts":"2026-11-12T10:00:00Z","role":"meta","title":"Fix sqlite lock","cwd":"~/projects/my-app"}""",
            """{"ts":"2026-11-12T10:00:01Z","role":"tool","summary":"Bash: leading-tool-cmd"}""",
            """{"ts":"2026-11-12T10:00:02Z","role":"user","text":"Why does sqlite lock during concurrent writes?"}""",
        };
        for (var i = 1; i <= 10; i++)
            lines.Add($$"""{"ts":"2026-11-12T10:00:{{10 + i:00}}Z","role":"tool","summary":"Edit: tweak-file-{{i}}.cs with extra padding to test dedupe and cap"}""");
        lines.Add("""{"ts":"2026-11-12T10:01:00Z","role":"assistant","text":"Set Pooling=False and WAL busy_timeout."}""");
        lines.Add("""{"ts":"2026-11-12T10:01:05Z","role":"tool","summary":"Bash: trailing-verify-cmd"}""");
        File.WriteAllText(path, string.Join('\n', lines) + "\n");

        var index = Open();
        index.SyncAll();

        // raw_sessions stores normalized fixed-width UTC ISO and exact entries count.
        var session = index.RawSessionsById(["workstation/claude/2026-11/tools-heavy"])["workstation/claude/2026-11/tools-heavy"];
        Assert.Equal(("workstation", "claude", "~/projects/my-app", "Fix sqlite lock"), (session.Machine, session.Client, session.Cwd, session.Title));
        Assert.Equal(("2026-11-12T10:00:00.000Z", "2026-11-12T10:01:05.000Z", lines.Count), (session.Started, session.Ended, session.Entries));

        // Leading and trailing tools attach to the single dialogue chunk (lines 2..15), folding the 10 middle tools to [10 tools].
        var hits = index.SearchRaw("leading-tool-cmd", null, new RawFilter());
        var hit = Assert.Single(hits);
        Assert.Equal((2, lines.Count), (hit.LineFrom, hit.LineTo));
        Assert.Contains("[10 tools]", hit.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("tweak-file-1.cs", hit.Text, StringComparison.Ordinal);

        // Embedding text has title (project) + pure dialogue, with zero tool placeholders or tool summaries.
        var embed = Assert.Single(index.PendingEmbeds(10)).Text;
        Assert.StartsWith("Fix sqlite lock (my-app)\nuser: Why does sqlite lock", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("[10 tools]", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("[1 tool]", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("leading-tool-cmd", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("tweak-file-1.cs", embed, StringComparison.Ordinal);

        // Tool summaries within the 250-char FTS cap are recallable via FTS5.
        Assert.Single(index.SearchRaw("tweak-file-1", null, new RawFilter()));
        // A pure-tool file produces zero chunks.
        Transcript("workstation/claude/2026-11/only-tools", ("tool", "Bash: echo hi"), ("tool", "Edit: foo.cs"));
        index.SyncAll();
        Assert.Empty(index.SearchRaw("echo", null, new RawFilter()));
    }

    [Fact]
    public void Long_single_turn_is_split_without_dropping_text()
    {
        var words = string.Join(' ', Enumerable.Range(1, 600).Select(n => $"w{n}"));
        Transcript("workstation/omp/2026-10/s2", ("assistant", words));
        var index = Open();

        index.SyncAll();

        var hits = index.Search(Layers.Raw, "w1 w300 w600", null).OrderBy(hit => hit.Ordinal).ToList();
        Assert.True(hits.Count >= 2);
        Assert.All(hits, hit => Assert.Equal((1, 1), (hit.LineFrom, hit.LineTo)));
        // Every continuation piece preserves the "assistant: " role prefix and drops no words.
        Assert.All(hits, hit => Assert.StartsWith("assistant: ", hit.Text, StringComparison.Ordinal));
        var restored = string.Join(' ', hits.Select(hit => hit.Text["assistant: ".Length..]));
        Assert.Equal(words.Split(' '), restored.Split(' '));
    }

    [Fact]
    public void Long_unspaced_turn_is_cut_into_even_pieces_without_splitting_a_surrogate_pair()
    {
        // >1600 characters: oversized exchange is split into even pieces; the emoji sits across the halfway point.
        var turn = new string('中', 849) + "😀" + new string('文', 850);
        Transcript("workstation/claude/2026-10/s3", ("assistant", turn));
        var index = Open();

        index.SyncAll();

        var hits = index.Search(Layers.Raw, "中中 文文", null).OrderBy(hit => hit.Ordinal).ToList();
        Assert.Equal(2, hits.Count);
        Assert.All(hits, hit => Assert.StartsWith("assistant: ", hit.Text, StringComparison.Ordinal));
        Assert.All(hits, hit => Assert.InRange(hit.Text.Length, 800, 950));
        Assert.Equal(turn, string.Concat(hits.Select(hit => hit.Text["assistant: ".Length..])));
        Assert.All(hits, hit => Assert.False(char.IsHighSurrogate(hit.Text[^1])));
    }

    [Fact]
    public void Exchange_within_hard_cap_stays_intact_and_never_exceeds_1600_characters()
    {
        Transcript("workstation/claude/2026-10/s4", ("user", "short " + new string('a', 288)), ("assistant", "long " + new string('b', 1184)));
        var index = Open();

        index.SyncAll();

        var hit = Assert.Single(index.Search(Layers.Raw, "short long", null));
        Assert.True(hit.Text.Length <= 1600, $"{hit.Text.Length} chars");
    }

    [Fact]
    public void Search_keeps_layers_apart()
    {
        Page("valkey", Header("Valkey 替代 Redis") + "缓存改用 Valkey。\n");
        Page("lesson", Header("Cache lesson") + "缓存预热要分批。\n");
        Transcript("workstation/claude/2026-10/s1", ("user", "缓存为什么失效"));
        var index = Open();
        index.SyncAll();

        Assert.Equal(["lesson", "valkey"], index.Search(Layers.Page, "缓存", null).Select(hit => hit.Source).Order());
        Assert.Equal(["workstation/claude/2026-10/s1"], index.Search(Layers.Raw, "缓存", null).Select(hit => hit.Source));
    }

    [Fact]
    public async Task Vectors_join_full_text_by_reciprocal_rank()
    {
        Page("eviction", Header("Eviction policy", "Session eviction") + "Use allkeys-lru for the session cache.\n");
        Page("backup", Header("Backups", "Nightly backups") + "Nightly snapshot of the primary.\n");
        var index = Open();
        index.SyncAll();

        Assert.Empty(index.Search(Layers.Page, "zzz", Embed("snapshot primary")));
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Empty(index.PendingEmbeds(10));

        var embedText = "Backups\nNightly backups\nNightly snapshot of the primary.";
        var hits = index.Search(Layers.Page, "zzz", Embed(embedText));
        Assert.Equal("backup", hits[0].Source);
        Assert.Equal(1.0 / 61, hits[0].Rrf, 9);
        var both = index.Search(Layers.Page, "snapshot", Embed(embedText));
        Assert.Equal(2.0 / 61, both[0].Rrf, 9);
    }

    [Fact]
    public async Task Rebuilt_index_gives_the_same_chunks_and_candidates()
    {
        Page("valkey", Header("Valkey") + "## Decision\nUse Valkey for the session cache.\n");
        Page("lesson", Header("Cache warmup") + "Warm the cache in batches.\n");
        Transcript("workstation/claude/2026-10/s1", ("user", "Why is the session cache cold?"), ("assistant", "It was flushed by the deploy."));
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var query = Embed("session cache");
        var before = (index.Search(Layers.Page, "session cache", query), index.Search(Layers.Raw, "session cache", query));
        index.Dispose();
        _indexes.Remove(index);
        File.Delete(Database);

        var rebuilt = Open();
        rebuilt.SyncAll();
        await rebuilt.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var after = (rebuilt.Search(Layers.Page, "session cache", query), rebuilt.Search(Layers.Raw, "session cache", query));

        Assert.Equal(before.Item1, after.Item1);
        Assert.Equal(before.Item2, after.Item2);
    }

    [Fact]
    public async Task Rebuild_after_incremental_updates_keeps_the_order_of_tied_hits()
    {
        Page("alpha", Header("Same") + "Identical body about cache eviction.\n");
        Page("zeta", Header("Same") + "Identical body about cache eviction.\n");
        var index = Open();
        index.SyncAll();
        Page("zeta", Header("Same") + "Changed for a moment.\n");
        index.SyncPage("zeta");
        Page("zeta", Header("Same") + "Identical body about cache eviction.\n");
        index.SyncPage("zeta");
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var query = Embed("cache eviction");
        var before = index.Search(Layers.Page, "cache eviction", query);
        index.Dispose();
        _indexes.Remove(index);
        File.Delete(Database);

        var rebuilt = Open();
        rebuilt.SyncAll();
        await rebuilt.FillVectorsAsync(StubEmbed, CancellationToken.None);

        Assert.Equal(["alpha", "zeta"], before.Select(hit => hit.Source));
        Assert.Equal(before, rebuilt.Search(Layers.Page, "cache eviction", query));
    }

    [Fact]
    public async Task Vectors_of_another_length_replace_the_stored_ones()
    {
        Page("valkey", Header("Valkey") + "Use Valkey.\n");
        Page("backup", Header("Backups") + "Nightly snapshot.\n");
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);

        Page("lesson", Header("Lesson") + "Warm the cache.\n");
        index.SyncPage("lesson");
        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray()), CancellationToken.None);

        // Every page now has a 3-dimension vector; none of the old 64-dimension ones is compared with the query.
        Assert.Empty(index.PendingEmbeds(10));
        Assert.Empty(index.Search(Layers.Page, "zzz", Embed("snapshot")));
        Assert.Equal(3, index.Search(Layers.Page, "zzz", [1, 0, 0]).Count);
    }

    [Fact]
    public void Changed_and_removed_files_are_reindexed()
    {
        Page("valkey", Header("Valkey") + "Use Valkey.\n");
        Transcript("workstation/claude/2026-10/s1", ("user", "flush the cache"));
        var index = Open();
        index.SyncAll();

        Page("valkey", Header("Valkey") + "Use Dragonfly instead.\n");
        Assert.Equal("valkey", index.SyncPage("valkey"));
        File.Delete(Path.Combine(Raw, "workstation/claude/2026-10/s1.jsonl"));
        index.SyncAll();

        Assert.DoesNotContain(index.Search(Layers.Page, "Use Valkey", null), hit => hit.Text.Contains("Use Valkey", StringComparison.Ordinal));
        Assert.Single(index.Search(Layers.Page, "Dragonfly", null));
        Assert.Empty(index.Search(Layers.Raw, "flush", null));
    }

    [Fact]
    public void Wikilinks_are_stored_as_outgoing_links()
    {
        Page("valkey", Header("Valkey") + "See [[incident-a]] and [[guide-b|guide]].\n");
        var index = Open();
        index.SyncAll();

        Assert.Equal(
            [new PageLink("valkey", "incident-a"), new PageLink("valkey", "guide-b")],
            index.Links(["valkey"]));
    }

    [Fact]
    public async Task Another_embedding_model_drops_stored_vectors()
    {
        Page("valkey", Header("Valkey") + "Use Valkey.\n");
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        index.Dispose();
        _indexes.Remove(index);

        var other = Open("other-model");

        Assert.Single(other.PendingEmbeds(10));
    }

    [Fact]
    public void Corrupt_database_page_is_rebuilt_automatically()
    {
        Page("valkey", Header("Valkey") + "Use Valkey for cache.\n");
        var index = Open();
        index.SyncAll();
        index.Dispose();
        _indexes.Remove(index);

        var bytes = File.ReadAllBytes(Database);
        // Corrupt data pages beyond the SQLite header/schema page.
        for (var i = Math.Min(bytes.Length - 1, 8192); i < bytes.Length; i++)
            bytes[i] = 0xFF;
        File.WriteAllBytes(Database, bytes);

        var recovered = Open();
        recovered.SyncAll();

        Assert.Single(recovered.Search(Layers.Page, "Valkey", null));
    }

    [Fact]
    public async Task Rebuild_clears_vectors_for_changed_embedding_dimensions()
    {
        Page("valkey", Header("Valkey") + "Use Valkey.\n");
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal(64, index.Dimensions);

        var (pages, _) = index.Rebuild();

        Assert.Equal(1, pages);
        Assert.Null(index.Dimensions);
        Assert.Single(index.PendingEmbeds(10));
        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray()), CancellationToken.None);
        Assert.Equal(3, index.Dimensions);
        Assert.Single(index.Search(Layers.Page, "zzz", [1, 0, 0]));
    }

    [Fact]
    public async Task ChunkStats_excludes_orphan_vectors_left_after_deletes_and_edits()
    {
        Page("alpha", Header("Alpha") + "First page content.\n");
        Page("beta", Header("Beta") + "Second page content.\n");
        var index = Open();
        index.SyncAll();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal((2, 2), index.ChunkStats());

        // Delete alpha and edit beta without re-embedding: both old hashes stay in vectors as orphans.
        File.Delete(_home.PathFor("context/pages/alpha.md"));
        Page("beta", Header("Beta") + "Updated content not embedded yet.\n");
        index.SyncAll();

        var (embedded, total) = index.ChunkStats();
        Assert.Equal(1, total);
        Assert.Equal(0, embedded);
        Assert.True(embedded <= total);

        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal((1, 1), index.ChunkStats());
    }
}
