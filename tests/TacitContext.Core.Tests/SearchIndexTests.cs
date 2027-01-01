using Microsoft.Data.Sqlite;
using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class SearchIndexTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly List<RawIndex> _indexes = [];

    public void Dispose()
    {
        foreach (var index in _indexes)
            index.Dispose();
        _home.Dispose();
    }

    private string Raw => _home.PathFor("raw");
    private string Database => _home.PathFor("cache/index.db");

    private RawIndex Open(string model = "stub-embed")
    {
        var index = new RawIndex(Database, Raw, model);
        _indexes.Add(index);
        return index;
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

    [Fact]
    public void Transcript_is_cut_into_turn_windows_with_folded_tools_and_dialogue_only_overlap()
    {
        var turns = Enumerable.Range(1, 12).Select(n => (n % 2 == 1 ? "user" : "assistant", $"turn{n} " + new string('x', 200))).ToList();
        turns.Insert(5, ("tool", "Bash: make build"));
        Transcript("workstation/claude/2026-10/s1", [.. turns]);
        var index = Open();

        index.Sync();

        var first = index.SearchRaw("turn2", null, new RawFilter()).Single();
        Assert.Equal("workstation/claude/2026-10/s1", first.Source);
        Assert.Equal((1, 4), (first.LineFrom, first.LineTo));
        Assert.StartsWith("user: turn1 ", first.Text, StringComparison.Ordinal);
        var toolHits = index.SearchRaw("make build", null, new RawFilter());
        Assert.Single(toolHits);
        Assert.Equal((5, 9), (toolHits[0].LineFrom, toolHits[0].LineTo));
        Assert.Contains("[1 tool]", toolHits[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("make build", toolHits[0].Text, StringComparison.Ordinal);
        Assert.All(index.SearchRaw("xxxx", null, new RawFilter(), candidates: 100), hit => Assert.True(hit.Text.Length <= 1600));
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
        index.Sync();

        var session = index.RawSessionsById(["workstation/claude/2026-11/tools-heavy"])["workstation/claude/2026-11/tools-heavy"];
        Assert.Equal(("workstation", "claude", "~/projects/my-app", "Fix sqlite lock"), (session.Machine, session.Client, session.Cwd, session.Title));
        Assert.Equal(("2026-11-12T10:00:00.000Z", "2026-11-12T10:01:05.000Z", lines.Count), (session.Started, session.Ended, session.Entries));

        var hits = index.SearchRaw("leading-tool-cmd", null, new RawFilter());
        var hit = Assert.Single(hits);
        Assert.Equal((2, lines.Count), (hit.LineFrom, hit.LineTo));
        Assert.Contains("[10 tools]", hit.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("tweak-file-1.cs", hit.Text, StringComparison.Ordinal);

        var embed = Assert.Single(index.PendingEmbeds(10)).Text;
        Assert.StartsWith("Fix sqlite lock (my-app)\nuser: Why does sqlite lock", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("[10 tools]", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("[1 tool]", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("leading-tool-cmd", embed, StringComparison.Ordinal);
        Assert.DoesNotContain("tweak-file-1.cs", embed, StringComparison.Ordinal);

        Assert.Single(index.SearchRaw("tweak-file-1", null, new RawFilter()));
        Transcript("workstation/claude/2026-11/only-tools", ("tool", "Bash: echo hi"), ("tool", "Edit: foo.cs"));
        index.Sync();
        Assert.Empty(index.SearchRaw("echo", null, new RawFilter()));
    }

    [Fact]
    public void Long_single_turn_is_split_without_dropping_text()
    {
        var words = string.Join(' ', Enumerable.Range(1, 600).Select(n => $"w{n}"));
        const string id = "workstation/omp/2026-10/s2";
        Transcript(id, ("assistant", words));
        var index = Open();

        index.Sync();

        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT text, line_from, line_to FROM chunks WHERE source = @id ORDER BY ordinal";
        cmd.Parameters.AddWithValue("@id", id);
        var stored = new List<(string Text, int LineFrom, int LineTo)>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                stored.Add((reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2)));
        }

        Assert.True(stored.Count >= 2);
        Assert.All(stored, chunk => Assert.Equal((1, 1), (chunk.LineFrom, chunk.LineTo)));
        Assert.All(stored, chunk => Assert.StartsWith("assistant: ", chunk.Text, StringComparison.Ordinal));
        var restored = string.Join(' ', stored.Select(chunk => chunk.Text["assistant: ".Length..]));
        Assert.Equal(words.Split(' '), restored.Split(' '));

        // Channel-level [L, L] dedup keeps only the best continuation for line 1 in a single channel query,
        // while specific queries still reach both ends.
        Assert.Single(index.SearchRaw("w1 w300 w600", null, new RawFilter()));
        Assert.Contains("w1 ", Assert.Single(index.SearchRaw("w1", null, new RawFilter())).Text, StringComparison.Ordinal);
        Assert.Contains("w600", Assert.Single(index.SearchRaw("w600", null, new RawFilter())).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Long_unspaced_turn_is_cut_into_even_pieces_without_splitting_a_surrogate_pair()
    {
        var turn = new string('中', 849) + "😀" + new string('文', 850);
        const string id = "workstation/claude/2026-10/s3";
        Transcript(id, ("assistant", turn));
        var index = Open();

        index.Sync();

        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT text FROM chunks WHERE source = @id ORDER BY ordinal";
        cmd.Parameters.AddWithValue("@id", id);
        var stored = new List<string>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
                stored.Add(reader.GetString(0));
        }

        Assert.Equal(2, stored.Count);
        Assert.All(stored, text => Assert.StartsWith("assistant: ", text, StringComparison.Ordinal));
        Assert.All(stored, text => Assert.InRange(text.Length, 800, 950));
        Assert.Equal(turn, string.Concat(stored.Select(text => text["assistant: ".Length..])));
        Assert.All(stored, text => Assert.False(char.IsHighSurrogate(text[^1])));

        Assert.Single(index.SearchRaw("中中 文文", null, new RawFilter()));
    }

    [Fact]
    public void Exchange_within_hard_cap_stays_intact_and_never_exceeds_1600_characters()
    {
        Transcript("workstation/claude/2026-10/s4", ("user", "short " + new string('a', 288)), ("assistant", "long " + new string('b', 1184)));
        var index = Open();

        index.Sync();

        var hit = Assert.Single(index.SearchRaw("short long", null, new RawFilter()));
        Assert.True(hit.Text.Length <= 1600, $"{hit.Text.Length} chars");
    }

    [Fact]
    public async Task Vectors_join_full_text_by_reciprocal_rank()
    {
        Transcript("workstation/claude/2026-10/eviction", ("user", "Use allkeys-lru for the session cache."));
        Transcript("workstation/claude/2026-10/backup", ("user", "Nightly snapshot of the primary."));
        var index = Open();
        index.Sync();

        Assert.Empty(index.SearchRaw("zzz", Embed("snapshot primary"), new RawFilter()));
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Empty(index.PendingEmbeds(10));

        var embedText = "Nightly snapshot of the primary.\nuser: Nightly snapshot of the primary.";
        var hits = index.SearchRaw("zzz", Embed(embedText), new RawFilter());
        Assert.Equal("workstation/claude/2026-10/backup", hits[0].Source);
        Assert.Equal(1.0 / 16, hits[0].Rrf, 9);
        var both = index.SearchRaw("snapshot", Embed(embedText), new RawFilter());
        Assert.Equal(2.0 / 16, both[0].Rrf, 9);
    }

    [Fact]
    public async Task Rebuilt_index_gives_the_same_chunks_and_candidates()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Why is the session cache cold?"), ("assistant", "It was flushed by the deploy."));
        Transcript("workstation/claude/2026-10/s2", ("user", "Warm the session cache in batches."));
        var index = Open();
        index.Sync();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var query = Embed("session cache");
        var before = index.SearchRaw("session cache", query, new RawFilter());
        index.Dispose();
        _indexes.Remove(index);
        File.Delete(Database);

        var rebuilt = Open();
        rebuilt.Sync();
        await rebuilt.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var after = rebuilt.SearchRaw("session cache", query, new RawFilter());

        Assert.Equal(before, after);
    }

    [Fact]
    public async Task Rebuild_after_incremental_updates_keeps_the_order_of_tied_hits()
    {
        Transcript("workstation/claude/2026-10/alpha", ("user", "Identical body about cache eviction."));
        Transcript("workstation/claude/2026-10/zeta", ("user", "Identical body about cache eviction."));
        var index = Open();
        index.Sync();
        Transcript("workstation/claude/2026-10/zeta", ("user", "Changed for a moment."));
        index.SyncTranscript("workstation/claude/2026-10/zeta.jsonl");
        Transcript("workstation/claude/2026-10/zeta", ("user", "Identical body about cache eviction."));
        index.SyncTranscript("workstation/claude/2026-10/zeta.jsonl");
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        var query = Embed("cache eviction");
        var before = index.SearchRaw("cache eviction", query, new RawFilter());
        index.Dispose();
        _indexes.Remove(index);
        File.Delete(Database);

        var rebuilt = Open();
        rebuilt.Sync();
        await rebuilt.FillVectorsAsync(StubEmbed, CancellationToken.None);

        Assert.Equal(["workstation/claude/2026-10/alpha", "workstation/claude/2026-10/zeta"], before.Select(hit => hit.Source));
        Assert.Equal(before, rebuilt.SearchRaw("cache eviction", query, new RawFilter()));
    }

    [Fact]
    public async Task Vectors_of_another_length_replace_the_stored_ones()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Use Valkey."));
        Transcript("workstation/claude/2026-10/s2", ("user", "Nightly snapshot."));
        var index = Open();
        index.Sync();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);

        Transcript("workstation/claude/2026-10/s3", ("user", "Warm the cache."));
        index.Sync();
        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray()), CancellationToken.None);

        Assert.Empty(index.PendingEmbeds(10));
        Assert.Empty(index.SearchRaw("zzz", Embed("snapshot"), new RawFilter()));
        Assert.Equal(3, index.SearchRaw("zzz", [1, 0, 0], new RawFilter()).Count);
    }

    [Fact]
    public void Changed_and_removed_transcripts_are_reindexed()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "flush the cache"));
        Transcript("workstation/claude/2026-10/s2", ("user", "keep Valkey running"));
        var index = Open();
        index.Sync();

        Transcript("workstation/claude/2026-10/s2", ("user", "switch to Dragonfly"));
        File.Delete(Path.Combine(Raw, "workstation/claude/2026-10/s1.jsonl"));
        index.Sync();

        Assert.Empty(index.SearchRaw("flush", null, new RawFilter()));
        Assert.Empty(index.SearchRaw("Valkey", null, new RawFilter()));
        Assert.Single(index.SearchRaw("Dragonfly", null, new RawFilter()));
    }

    [Fact]
    public async Task Another_embedding_model_drops_stored_vectors()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Use Valkey."));
        var index = Open();
        index.Sync();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        index.Dispose();
        _indexes.Remove(index);

        var other = Open("other-model");

        Assert.Single(other.PendingEmbeds(10));
    }

    [Fact]
    public void Corrupt_database_page_is_rebuilt_automatically()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Use Valkey for cache."));
        var index = Open();
        index.Sync();
        index.Dispose();
        _indexes.Remove(index);

        var bytes = File.ReadAllBytes(Database);
        for (var i = Math.Min(bytes.Length - 1, 8192); i < bytes.Length; i++)
            bytes[i] = 0xFF;
        File.WriteAllBytes(Database, bytes);

        var recovered = Open();
        recovered.Sync();

        Assert.Single(recovered.SearchRaw("Valkey", null, new RawFilter()));
    }

    [Fact]
    public void Schema_v2_database_is_rebuilt_to_v3_without_legacy_page_tables()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Upgrade schema to v3 cleanly."));
        Directory.CreateDirectory(Path.GetDirectoryName(Database)!);
        using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            legacy.Open();
            using var cmd = legacy.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE VIRTUAL TABLE pages_fts USING fts5 (header, body);
                CREATE TABLE links (source TEXT NOT NULL, target TEXT NOT NULL);
                INSERT INTO meta (key, value) VALUES ('schema', '2');
                """;
            cmd.ExecuteNonQuery();
        }

        var upgraded = Open();
        upgraded.Sync();
        Assert.Single(upgraded.SearchRaw("schema", null, new RawFilter()));
        upgraded.Dispose();
        _indexes.Remove(upgraded);

        using var check = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        check.Open();
        using var schemaCmd = check.CreateCommand();
        schemaCmd.CommandText = "SELECT value FROM meta WHERE key = 'schema'";
        Assert.Equal(RawIndex.SchemaVersion, (string?)schemaCmd.ExecuteScalar());
        using var vocabCmd = check.CreateCommand();
        vocabCmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name = 'raw_fts_vocab'";
        Assert.Equal(0L, (long)vocabCmd.ExecuteScalar()!);
        using var tablesCmd = check.CreateCommand();
        tablesCmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('pages_fts', 'links', 'sources', 'vectors')";
        Assert.Equal(0L, (long)tablesCmd.ExecuteScalar()!);
    }

    [Fact]
    public async Task Rebuild_clears_vectors_for_changed_embedding_dimensions()
    {
        Transcript("workstation/claude/2026-10/s1", ("user", "Use Valkey."));
        var index = Open();
        index.Sync();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal(64, index.Dimensions);

        var transcripts = index.Rebuild();

        Assert.Equal(1, transcripts);
        Assert.Null(index.Dimensions);
        Assert.Single(index.PendingEmbeds(10));
        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray()), CancellationToken.None);
        Assert.Equal(3, index.Dimensions);
        Assert.Single(index.SearchRaw("zzz", [1, 0, 0], new RawFilter()));
    }

    [Fact]
    public async Task ChunkStats_excludes_orphan_vectors_left_after_deletes_and_edits()
    {
        Transcript("workstation/claude/2026-10/alpha", ("user", "First transcript content."));
        Transcript("workstation/claude/2026-10/beta", ("user", "Second transcript content."));
        var index = Open();
        index.Sync();
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal((2, 2), index.ChunkStats());

        File.Delete(_home.PathFor("raw/workstation/claude/2026-10/alpha.jsonl"));
        Transcript("workstation/claude/2026-10/beta", ("user", "Updated content not embedded yet."));
        index.Sync();

        var (embedded, total) = index.ChunkStats();
        Assert.Equal(1, total);
        Assert.Equal(0, embedded);
        Assert.True(embedded <= total);

        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Equal((1, 1), index.ChunkStats());
    }
}
