using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class VectorsDbTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    private string RawDir => _home.PathFor("raw");
    private string IndexDb => _home.PathFor("cache/index.db");
    private string VectorsDb => _home.PathFor("cache/vectors.db");

    private void WriteTranscript(string id, params (string Role, string Text)[] lines)
    {
        var path = Path.Combine(RawDir, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var jsonLines = lines.Select(l =>
            l.Role == "tool"
                ? $$"""{"ts":"2026-12-10T09:00:00Z","role":"tool","summary":{{System.Text.Json.JsonSerializer.Serialize(l.Text)}}}"""
                : $$"""{"ts":"2026-12-10T09:00:00Z","role":"{{l.Role}}","text":{{System.Text.Json.JsonSerializer.Serialize(l.Text)}}}""");
        File.WriteAllText(path, string.Join('\n', jsonLines) + "\n");
    }

    private static Task<float[][]?> StubEmbed(IReadOnlyList<string> texts, CancellationToken _) =>
        Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 2, 3, 4 }).ToArray());

    [Fact]
    public async Task New_index_creates_v4_index_db_and_separate_wal_vectors_db()
    {
        WriteTranscript("workstation/claude/2026-12/s1", ("user", "Separate vectors db verification."));

        using (var index = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            index.Sync();
            await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
            Assert.Equal((1, 1), index.ChunkStats());
            Assert.Equal(4, index.Dimensions);
            Assert.Equal(VectorsDb, index.VectorsPath);
        }

        Assert.True(File.Exists(IndexDb));
        Assert.True(File.Exists(VectorsDb));

        using (var idxConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            idxConn.Open();
            Assert.Equal(RawIndex.SchemaVersion, idxConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'schema'"));
            Assert.Null(idxConn.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = 'embedding_model'"));
            var objects = idxConn.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table'").ToHashSet(StringComparer.Ordinal);
            Assert.Contains("raw_fts", objects);
            Assert.DoesNotContain("raw_fts_vocab", objects);
            Assert.DoesNotContain("vectors", objects);
            var ftsCols = idxConn.Query<string>("SELECT name FROM pragma_table_info('raw_fts')").ToList();
            Assert.Equal(["header", "context", "dialogue", "tools"], ftsCols);
        }

        using (var vecConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = VectorsDb, Pooling = false }.ToString()))
        {
            vecConn.Open();
            Assert.Equal("wal", vecConn.ExecuteScalar<string>("PRAGMA journal_mode")?.ToLowerInvariant());
            Assert.Equal("2", vecConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'schema'"));
            Assert.Equal("embed-v1", vecConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'embedding_model'"));
            Assert.Equal("4", vecConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'embedding_dimensions'"));
            Assert.Equal(1, vecConn.ExecuteScalar<int>("SELECT count(*) FROM vectors"));
        }
    }

    [Fact]
    public async Task Rebuilding_or_corrupting_only_index_db_preserves_vectors_db_and_model_metadata()
    {
        WriteTranscript("workstation/claude/2026-12/s1", ("user", "Keep expensive vectors when index.db resets."));

        using (var index = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            index.Sync();
            await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
            Assert.Empty(index.PendingEmbeds(10));
        }

        // 1. Delete index.db only -> vectors.db stays intact and PendingEmbeds() is empty after Sync().
        foreach (var suffix in (string[])["", "-wal", "-shm", "-journal"])
            File.Delete(IndexDb + suffix);

        using (var reopened = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            reopened.Sync();
            Assert.Empty(reopened.PendingEmbeds(10));
            Assert.Equal((1, 1), reopened.ChunkStats());
            Assert.Equal(4, reopened.Dimensions);
        }

        // 2. Corrupt index.db only -> index.db rebuilds while vectors.db stays intact.
        File.WriteAllBytes(IndexDb, new byte[4096]);
        using (var recovered = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            recovered.Sync();
            Assert.Empty(recovered.PendingEmbeds(10));
            Assert.Equal((1, 1), recovered.ChunkStats());
            Assert.Single(recovered.SearchRaw("expensive", [1, 2, 3, 4], new RawFilter()));
        }

        // 3. Downgrade index.db schema only -> index.db rebuilds while vectors.db stays intact.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            conn.Execute("UPDATE meta SET value = '3' WHERE key = 'schema'");
        }

        using (var upgraded = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            upgraded.Sync();
            Assert.Empty(upgraded.PendingEmbeds(10));
            Assert.Equal((1, 1), upgraded.ChunkStats());
        }
    }

    [Fact]
    public async Task Corrupting_only_vectors_db_recreates_vectors_db_without_losing_index_db()
    {
        WriteTranscript("workstation/claude/2026-12/s1", ("user", "Preserve text index when vectors.db is corrupted."));

        using (var index = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            index.Sync();
            await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
            Assert.Empty(index.PendingEmbeds(10));
        }

        // Corrupt vectors.db only while keeping index.db intact.
        foreach (var suffix in (string[])["-wal", "-shm", "-journal"])
            File.Delete(VectorsDb + suffix);
        File.WriteAllBytes(VectorsDb, Enumerable.Repeat((byte)0xFF, 4096).ToArray());

        // Without calling Sync(), index.db's existing chunks and FTS must still be intact, while vectors.db is freshly rebuilt.
        using var recovered = new RawIndex(IndexDb, RawDir, "embed-v1");
        Assert.Single(recovered.SearchRaw("Preserve", null, new RawFilter()));
        Assert.Single(recovered.PendingEmbeds(10));
        Assert.Equal((0, 1), recovered.ChunkStats());
        Assert.Null(recovered.Dimensions);

        await recovered.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Empty(recovered.PendingEmbeds(10));
        Assert.Equal((1, 1), recovered.ChunkStats());
    }

    [Fact]
    public async Task Rebuild_resets_both_databases_and_legacy_v3_index_upgrades_cleanly_without_migration_glue()
    {
        WriteTranscript("workstation/claude/2026-12/s1", ("user", "Clean v3 to v4 upgrade without glue."));

        // Seed a legacy Schema v3 index.db containing an old embedded vectors table and NO vectors.db.
        Directory.CreateDirectory(Path.GetDirectoryName(IndexDb)!);
        using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            legacy.Open();
            legacy.Execute("""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE vectors (hash TEXT PRIMARY KEY, vector BLOB NOT NULL);
                INSERT INTO meta (key, value) VALUES ('schema', '3');
                INSERT INTO meta (key, value) VALUES ('embedding_model', 'embed-v1');
                INSERT INTO vectors (hash, vector) VALUES ('legacy-hash', X'0000803F');
                """);
        }
        Assert.False(File.Exists(VectorsDb));

        using var index = new RawIndex(IndexDb, RawDir, "embed-v1");
        index.Sync();
        Assert.True(File.Exists(VectorsDb));
        Assert.Single(index.PendingEmbeds(10));
        await index.FillVectorsAsync(StubEmbed, CancellationToken.None);
        Assert.Empty(index.PendingEmbeds(10));

        // Rebuild() resets both index.db and vectors.db.
        var count = index.Rebuild();
        Assert.Equal(1, count);
        Assert.Single(index.PendingEmbeds(10));
        Assert.Null(index.Dimensions);
    }

    [Fact]
    public async Task Switching_embedding_model_clears_stale_dimensions_in_vec_meta()
    {
        WriteTranscript("workstation/claude/2026-12/s1", ("user", "Switch embedding model cleanly."));

        using (var first = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            first.Sync();
            await first.FillVectorsAsync(StubEmbed, CancellationToken.None);
            Assert.Equal(4, first.Dimensions);
        }

        // Reopen with a different model -> vectors and stale embedding_dimensions are cleared immediately.
        using var second = new RawIndex(IndexDb, RawDir, "embed-v2");
        Assert.Null(second.Dimensions);
        Assert.Single(second.PendingEmbeds(10));
    }
}
