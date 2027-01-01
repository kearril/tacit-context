using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Index;
using TacitContext.Core.Search;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

public sealed class RawIndexHotpathTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    private string RawDir => _home.PathFor("raw");
    private string IndexDb => _home.PathFor("cache/index.db");
    private string VectorsDb => _home.PathFor("cache/vectors.db");

    private void WriteTranscript(string id, IEnumerable<string> jsonLines)
    {
        var path = Path.Combine(RawDir, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', jsonLines) + "\n");
    }

    private void WriteSimpleTranscript(string id, string userText, string ts = "2026-12-10T09:00:00Z", string cwd = "/work/my-app") =>
        WriteTranscript(id, [
            $$"""{"ts":"{{ts}}","role":"meta","title":"Session","cwd":{{JsonSerializer.Serialize(cwd)}}}""",
            $$"""{"ts":"{{ts}}","role":"user","text":{{JsonSerializer.Serialize(userText)}}}""",
        ]);

    private static double ExactCosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }
        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom > 0 ? dot / denom : 0;
    }

    [Fact]
    public async Task Stored_unit_vectors_and_unrolled_dot_product_match_exact_cosine_including_zero_vectors_and_dimension_change()
    {
        const int dim = 73; // intentionally non-multiple of SIMD width * 4 to exercise tail loops
        var rng = new Random(20270101);
        var vectorsByMarker = new Dictionary<string, float[]>(StringComparer.Ordinal);
        var sessionIds = new List<string>();

        for (var i = 0; i < 18; i++)
        {
            var id = $"workstation/claude/2026-12/s{i:D2}";
            var marker = $"marker_{i:D2}";
            sessionIds.Add(id);
            WriteSimpleTranscript(id, $"Vector accuracy payload {marker}.");

            var raw = new float[dim];
            if (i == 0)
            {
                // All-zero vector must remain zero and produce cosine 0.
            }
            else if (i is 1 or 2)
            {
                // Two distinct sessions with identical direction (exact power-of-two scales 1024x vs 1/1024x, zero IEEE-754 mantissa drift)
                // to verify tie-breaking deterministically orders s01 before s02.
                var scale = i == 1 ? 1024f : 1f / 1024f;
                for (var d = 0; d < dim; d++)
                    raw[d] = (d % 5 == 0 ? 1.5f : -0.4f) * scale;
            }
            else
            {
                var scale = (i % 3) switch { 0 => 500f, 1 => 0.01f, _ => 1f };
                for (var d = 0; d < dim; d++)
                    raw[d] = (float)(rng.NextDouble() * 2.0 - 1.0) * scale;
            }

            vectorsByMarker[marker] = raw;
        }

        float[] VectorFor(string embedText)
        {
            foreach (var (marker, vec) in vectorsByMarker)
                if (embedText.Contains(marker, StringComparison.Ordinal))
                    return vec;
            throw new InvalidOperationException($"Missing vector for {embedText}");
        }

        using (var index = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            index.Sync();
            await index.FillVectorsAsync(
                (texts, _) => Task.FromResult<float[][]?>(texts.Select(VectorFor).ToArray()),
                CancellationToken.None,
                batch: 5);

            // Verify vectors persisted in vectors.db are already L2 unit vectors (except zero vector).
            using (var vecConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = VectorsDb, Pooling = false }.ToString()))
            {
                vecConn.Open();
                var blobs = vecConn.Query<byte[]>("SELECT vector FROM vectors").ToList();
                Assert.Equal(18, blobs.Count);
                var unitCount = 0;
                var zeroCount = 0;
                foreach (var blob in blobs)
                {
                    var floats = MemoryMarshal.Cast<byte, float>(blob);
                    var norm = Math.Sqrt(RawIndex.DotProduct(floats, floats));
                    if (norm == 0)
                        zeroCount++;
                    else
                    {
                        Assert.InRange(Math.Abs(norm - 1.0), 0.0, 1e-5);
                        unitCount++;
                    }
                }
                Assert.Equal(17, unitCount);
                Assert.Equal(1, zeroCount);
            }

            // Query with non-unit vector and compare Top-K ordering against exact double-precision cosine.
            var query = new float[dim];
            for (var d = 0; d < dim; d++)
                query[d] = (float)(rng.NextDouble() * 2.0 - 1.0) * 123f;

            var queryUnit = RawIndex.NormalizeUnit(query);
            foreach (var raw in vectorsByMarker.Values)
            {
                var docUnit = RawIndex.NormalizeUnit(raw);
                var dot = RawIndex.DotProduct(docUnit, queryUnit);
                var exact = ExactCosine(raw, query);
                Assert.InRange(Math.Abs(dot - exact), 0.0, 1e-5);
            }

            var expectedOrder = sessionIds
                .Select((id, idx) => (Id: id, Cos: ExactCosine(vectorsByMarker[$"marker_{idx:D2}"], query)))
                .OrderByDescending(x => x.Cos)
                .ThenBy(x => x.Id, StringComparer.Ordinal)
                .Take(10)
                .Select(x => x.Id)
                .ToList();

            var actual = index.SearchRaw("zzz_no_fts_match", query, new RawFilter(), candidates: 10);
            Assert.Equal(expectedOrder, actual.Select(h => h.Source).ToList());

            // Zero query vector produces 0 for every doc and breaks ties deterministically by (source, ordinal).
            var zeroHits = index.SearchRaw("zzz_no_fts_match", new float[dim], new RawFilter(), candidates: 5);
            Assert.Equal(sessionIds.Take(5).ToList(), zeroHits.Select(h => h.Source).ToList());
            Assert.Equal(1, index.VectorCacheLoadCount);

            // Runtime dimension change on the SAME instance whose 73-dim vector cache is already loaded:
            // adding a new session and embedding with dim=5 must clear vec.vectors, invalidate the loaded 73-dim cache,
            // and serve 5-dim queries cleanly on the next search without reopening or calling Rebuild().
            WriteSimpleTranscript("workstation/claude/2026-12/dim-change", "New session embedded with dim 5.");
            index.Sync();
            await index.FillVectorsAsync(
                (texts, _) => Task.FromResult<float[][]?>(texts.Select((_, i) => new float[] { i + 1, 2, 3, 4, 5 }).ToArray()),
                CancellationToken.None,
                batch: 1);
            Assert.Equal(5, index.Dimensions);
            // Searching immediately reloads the invalidated cache with the new 5-dim vectors.
            var dim5Hits = index.SearchRaw("zzz_no_fts_match", [1, 2, 3, 4, 5], new RawFilter(), candidates: 5);
            Assert.Equal(5, dim5Hits.Count);
            Assert.Equal(2, index.VectorCacheLoadCount);
            // Querying with the stale 73-dim vector returns empty rather than corrupting or crashing.
            Assert.Empty(index.SearchRaw("zzz_no_fts_match", query, new RawFilter(), candidates: 5));
        }
    }

    [Fact]
    public async Task Slab_vector_cache_supports_incremental_32_vector_writes_slot_reuse_and_filtered_search_without_reloading()
    {
        // Seed 280 sessions (> 1 slab of 256 slots) so multi-slab traversal is exercised.
        const int initialCount = 280;
        const int dim = 16;

        static float[] MakeBasis(int idx)
        {
            var v = new float[dim];
            v[idx % dim] = 10f;
            v[(idx + 1) % dim] = 1f + (idx % 7) * 0.1f;
            return v;
        }

        for (var i = 0; i < initialCount; i++)
        {
            var machine = i % 2 == 0 ? "workstation" : "dev-box";
            var cwd = i % 3 == 0 ? "/work/alpha" : "/work/beta";
            WriteSimpleTranscript($"{machine}/claude/2026-12/s{i:D4}", $"Initial session content number {i:D4}.", cwd: cwd);
        }

        using var index = new RawIndex(IndexDb, RawDir, "embed-v1");
        index.Sync();
        var nextVecId = 0;
        await index.FillVectorsAsync(
            (texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => MakeBasis(nextVecId++)).ToArray()),
            CancellationToken.None,
            batch: 64);

        // First vector search triggers exactly one cold load.
        var query = new float[dim];
        query[0] = 1f;
        var coldHits = index.SearchRaw("zzz_no_fts_match", query, new RawFilter(), candidates: 10);
        Assert.Equal(10, coldHits.Count);
        Assert.Equal(1, index.VectorCacheLoadCount);
        Assert.Equal((initialCount, initialCount, 0), index.VectorCacheSlotStats);

        // Incrementally add 32 brand-new sessions and embed them -> cache updates in place (LoadCount stays 1).
        var hotVector = new float[dim];
        hotVector[7] = 100f;
        for (var i = 0; i < 32; i++)
            WriteSimpleTranscript($"workstation/claude/2026-12/inc{i:D2}", $"Incremental batch item {i:D2}.", cwd: "/work/inc");

        index.Sync();
        await index.FillVectorsAsync(
            (texts, _) => Task.FromResult<float[][]?>(texts.Select((_, j) => j == 0 ? hotVector : MakeBasis(j)).ToArray()),
            CancellationToken.None,
            batch: 32);

        var incQuery = new float[dim];
        incQuery[7] = 1f;
        var incHits = index.SearchRaw("zzz_no_fts_match", incQuery, new RawFilter(Cwd: "/work/inc"), candidates: 10);
        Assert.NotEmpty(incHits);
        Assert.All(incHits, h => Assert.StartsWith("workstation/claude/2026-12/inc", h.Source, StringComparison.Ordinal));
        Assert.Equal(1, index.VectorCacheLoadCount);
        Assert.Equal((initialCount + 32, initialCount + 32, 0), index.VectorCacheSlotStats);

        // Delete 40 sessions -> their slots are recycled into the free list.
        var deletedIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 40; i++)
        {
            var machine = i % 2 == 0 ? "workstation" : "dev-box";
            var id = $"{machine}/claude/2026-12/s{i:D4}";
            deletedIds.Add(id);
            File.Delete(Path.Combine(RawDir, id + ".jsonl"));
        }
        index.Sync();
        var afterDelete = index.VectorCacheSlotStats;
        Assert.Equal(initialCount + 32 - 40, afterDelete.ActiveSlots);
        Assert.Equal(40, afterDelete.FreeSlots);
        Assert.Equal(1, index.VectorCacheLoadCount);

        // Add 40 replacement sessions -> free slots are reused without growing TotalSlots.
        for (var i = 0; i < 40; i++)
            WriteSimpleTranscript($"workstation/claude/2026-12/rep{i:D2}", $"Replacement session {i:D2}.", cwd: "/work/rep");
        index.Sync();
        await index.FillVectorsAsync(
            (texts, _) => Task.FromResult<float[][]?>(texts.Select((_, j) => MakeBasis(j)).ToArray()),
            CancellationToken.None,
            batch: 32);

        var afterReuse = index.VectorCacheSlotStats;
        Assert.Equal(initialCount + 32, afterReuse.ActiveSlots);
        Assert.Equal(initialCount + 32, afterReuse.TotalSlots);
        Assert.Equal(0, afterReuse.FreeSlots);
        Assert.Equal(1, index.VectorCacheLoadCount);

        // In-place update of an existing session recycles its old vector slot and reuses it after re-embedding.
        const string updatedId = "workstation/claude/2026-12/rep00";
        WriteSimpleTranscript(updatedId, "In-place updated session body with brand new embedding.", cwd: "/work/rep");
        index.Sync();
        var afterInPlaceSync = index.VectorCacheSlotStats;
        Assert.Equal(initialCount + 32 - 1, afterInPlaceSync.ActiveSlots);
        Assert.Equal(1, afterInPlaceSync.FreeSlots);
        Assert.Equal(1, index.VectorCacheLoadCount);

        var updatedVec = new float[dim];
        updatedVec[11] = 100f;
        await index.FillVectorsAsync(
            (texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => updatedVec).ToArray()),
            CancellationToken.None,
            batch: 32);
        var afterInPlaceEmbed = index.VectorCacheSlotStats;
        Assert.Equal(initialCount + 32, afterInPlaceEmbed.ActiveSlots);
        Assert.Equal(initialCount + 32, afterInPlaceEmbed.TotalSlots);
        Assert.Equal(0, afterInPlaceEmbed.FreeSlots);
        Assert.Equal(1, index.VectorCacheLoadCount);

        var updatedQuery = new float[dim];
        updatedQuery[11] = 1f;
        var updatedHits = index.SearchRaw("zzz_no_fts_match", updatedQuery, new RawFilter(Cwd: "/work/rep"), candidates: 5);
        Assert.Equal(updatedId, updatedHits[0].Source);

        // Deleted sessions never reappear in vector results, and machine filter restricts candidates cleanly.
        var filtered = index.SearchRaw("zzz_no_fts_match", query, new RawFilter(Machine: "dev-box"), candidates: 80);
        Assert.NotEmpty(filtered);
        Assert.All(filtered, h =>
        {
            Assert.StartsWith("dev-box/", h.Source, StringComparison.Ordinal);
            Assert.DoesNotContain(h.Source, deletedIds);
        });
    }

    [Fact]
    public void Fts_search_matches_windowed_bm25_order_with_per_session_cap_and_filters()
    {
        // Build 6 sessions, each with 6 distinct chunks (> MaxPerSession=3) containing the shared term "quasar".
        var pad = new string('w', 1100);
        for (var s = 0; s < 6; s++)
        {
            var machine = s < 3 ? "workstation" : "dev-box";
            var lines = new List<string>
            {
                $$"""{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Session {{s}}","cwd":"/work/app-{{s}}"}""",
            };
            for (var t = 0; t < 6; t++)
            {
                var repeat = string.Join(' ', Enumerable.Repeat("quasar", 1 + ((s + t) % 4)));
                lines.Add($$"""{"ts":"2026-12-10T09:{{t:D2}}:00Z","role":"user","text":"Turn {{t}} {{repeat}} {{pad}}"}""");
                lines.Add($$"""{"ts":"2026-12-10T09:{{t:D2}}:30Z","role":"assistant","text":"Ack turn {{t}}."}""");
            }
            WriteTranscript($"{machine}/claude/2026-12/s{s}", lines);
        }

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        // Compare in-memory FTS ranking in SearchRaw against the reference SQL window query directly on index.db.
        List<(string Source, int Ordinal)> ExpectedViaWindow(string? machineFilter, int limit)
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString());
            conn.Open();
            var filterSql = machineFilter is null ? "" : " AND r.machine = @machine";
            var sql = $"""
                WITH matched AS (
                    SELECT c.source, c.ordinal, bm25(raw_fts, 0.35, 0.35, 1.0, 0.55) AS score
                    FROM raw_fts f
                    JOIN chunks c ON c.id = f.rowid
                    JOIN raw_sessions r ON r.id = c.source
                    WHERE raw_fts MATCH '"quasar"'{filterSql}
                ),
                capped AS (
                    SELECT source, ordinal, score,
                           ROW_NUMBER() OVER (PARTITION BY source ORDER BY score ASC, ordinal ASC) AS rn
                    FROM matched
                )
                SELECT source, ordinal FROM capped
                WHERE rn <= 3
                ORDER BY score ASC, source ASC, ordinal ASC
                LIMIT @limit
                """;
            return conn.Query<(string Source, int Ordinal)>(sql, new { machine = machineFilter, limit }).ToList();
        }

        var unfiltered = index.SearchRaw("quasar", null, new RawFilter(), candidates: 15);
        Assert.Equal(ExpectedViaWindow(null, 15), unfiltered.Select(h => (h.Source, h.Ordinal)).ToList());
        Assert.All(unfiltered.GroupBy(h => h.Source), g => Assert.True(g.Count() <= 3));

        var filtered = index.SearchRaw("quasar", null, new RawFilter(Machine: "dev-box"), candidates: 10);
        Assert.Equal(ExpectedViaWindow("dev-box", 10), filtered.Select(h => (h.Source, h.Ordinal)).ToList());
        Assert.All(filtered, h => Assert.StartsWith("dev-box/", h.Source, StringComparison.Ordinal));
    }

    [Fact]
    public void In_memory_dialogue_df_stays_exact_across_inserts_updates_deletes_and_cold_reopen()
    {
        WriteTranscript("workstation/claude/2026-12/s1", [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"MenuBarAgent café がぎぐ 数据库"}""",
            """{"ts":"2026-12-10T09:00:05Z","role":"tool","summary":"Bash: tool_only_token"}""",
        ]);
        WriteTranscript("workstation/claude/2026-12/s2", [
            """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Café 数据库 迁移"}""",
        ]);

        var probeTerms = new[] { "menubaragent", "cafe", "がぎ", "ぎぐ", "数据", "据库", "迁移", "tool_only_token", "freshword" };

        using var live = new RawIndex(IndexDb, RawDir, null);
        live.Sync();

        // Trigger initial lazy load of _dialogueDf.
        var initial = live.GetDialogueDocumentFrequencies(probeTerms);
        Assert.Equal(2, initial.TotalChunks);
        Assert.Equal(1, initial.DocFrequencies["menubaragent"]);
        Assert.Equal(2, initial.DocFrequencies["cafe"]);
        Assert.Equal(1, initial.DocFrequencies["がぎ"]);
        Assert.Equal(2, initial.DocFrequencies["数据"]);
        Assert.False(initial.DocFrequencies.ContainsKey("tool_only_token"));

        // 1. Add a new session while _dialogueDf is loaded.
        WriteSimpleTranscript("workstation/claude/2026-12/s3", "FreshWord and café notes.");
        live.Sync();

        // 2. Modify s1 (drops MenuBarAgent and がぎぐ, adds FreshWord).
        WriteSimpleTranscript("workstation/claude/2026-12/s1", "Replaced body with FreshWord only.");
        live.Sync();

        // 3. Delete s2 completely.
        File.Delete(Path.Combine(RawDir, "workstation/claude/2026-12/s2.jsonl"));
        live.Sync();

        var afterMutations = live.GetDialogueDocumentFrequencies(probeTerms);
        Assert.Equal(2, afterMutations.TotalChunks);
        Assert.False(afterMutations.DocFrequencies.ContainsKey("menubaragent"));
        Assert.False(afterMutations.DocFrequencies.ContainsKey("がぎ"));
        Assert.False(afterMutations.DocFrequencies.ContainsKey("数据"));
        Assert.Equal(1, afterMutations.DocFrequencies["cafe"]);
        Assert.Equal(2, afterMutations.DocFrequencies["freshword"]);

        // Reopen a fresh RawIndex instance and verify cold load produces the exact same dictionary values.
        using var cold = new RawIndex(IndexDb, RawDir, null);
        var fromCold = cold.GetDialogueDocumentFrequencies(probeTerms);
        Assert.Equal(afterMutations.TotalChunks, fromCold.TotalChunks);
        Assert.Equal(afterMutations.DocFrequencies, fromCold.DocFrequencies);
    }

    [Fact]
    public void CollectDistinctIndexedTerms_handles_unpaired_utf16_surrogates_without_throwing()
    {
        var rawWithSurrogates = "Broken \uD800 standalone and mid\uD800word beside alphatoken \uDC00 代理测试";
        var indexed = IndexText.ForIndex(rawWithSurrogates);
        var terms = new HashSet<string>(StringComparer.Ordinal);

        IndexText.CollectDistinctIndexedTerms(indexed, terms);

        Assert.Contains("broken", terms);
        Assert.Contains("standalone", terms);
        Assert.Contains("mid", terms);
        Assert.Contains("word", terms);
        Assert.Contains("alphatoken", terms);
        Assert.Contains("代理", terms);
        Assert.Contains("理测", terms);
        Assert.Contains("测试", terms);
    }

    [Fact]
    public async Task PendingEmbeds_cursor_backfills_all_chunks_once_including_concurrent_insertions_with_smaller_hashes()
    {
        for (var i = 0; i < 75; i++)
            WriteSimpleTranscript($"workstation/claude/2026-12/b{i:D3}", $"Unique backfill text payload {i:D3}.");

        using var index = new RawIndex(IndexDb, RawDir, "embed-v1");
        index.Sync();

        var embeddedTexts = new List<string>();
        var batches = 0;
        var injected = false;
        await index.FillVectorsAsync(
            (texts, _) =>
            {
                batches++;
                embeddedTexts.AddRange(texts);
                // After the first batch advances the cursor, write 5 more transcripts (some will hash below cursor).
                if (!injected && batches == 2)
                {
                    injected = true;
                    for (var k = 0; k < 5; k++)
                        WriteSimpleTranscript($"workstation/claude/2026-12/late{k}", $"Late concurrent payload {k}.");
                    index.Sync();
                }

                return Task.FromResult<float[][]?>(texts.Select((_, j) => new float[] { 1, j + 1, 2, 3 }).ToArray());
            },
            CancellationToken.None,
            batch: 32);

        Assert.Equal((80, 80), index.ChunkStats());
        Assert.Empty(index.PendingEmbeds(10));
        // Every unique chunk was embedded exactly once (no duplicate re-embedding).
        Assert.Equal(80, embeddedTexts.Count);
        Assert.Equal(80, embeddedTexts.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Legacy_v4_index_and_v1_vectors_db_auto_rebuild_without_touching_capture_db()
    {
        WriteSimpleTranscript("workstation/claude/2026-12/s1", "Auto upgrade v4 and v1 cleanly.");

        var stateDir = _home.PathFor("state");
        Directory.CreateDirectory(stateDir);
        var marks = new CaptureMarks(stateDir);
        marks.RecordRuns([new CaptureRunUpdate("claude", "2026-12-10T09:00:00.000Z", Succeeded: true, Captured: true, Error: null)]);
        var captureBytesBefore = File.ReadAllBytes(marks.DatabasePath);

        Directory.CreateDirectory(Path.GetDirectoryName(IndexDb)!);
        using (var oldIdx = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            oldIdx.Open();
            oldIdx.Execute("""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO meta (key, value) VALUES ('schema', '4');
                """);
        }
        using (var oldVec = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = VectorsDb, Pooling = false }.ToString()))
        {
            oldVec.Open();
            oldVec.Execute("""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE vectors (hash TEXT PRIMARY KEY, vector BLOB NOT NULL);
                INSERT INTO meta (key, value) VALUES ('schema', '1');
                INSERT INTO vectors (hash, vector) VALUES ('unnormalized-v1', X'0000A040');
                """);
        }

        using (var index = new RawIndex(IndexDb, RawDir, "embed-v1"))
        {
            index.Sync();
            Assert.Equal((0, 1), index.ChunkStats());
            Assert.Single(index.PendingEmbeds(10));
            await index.FillVectorsAsync(
                (texts, _) => Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 3, 4, 0, 0 }).ToArray()),
                CancellationToken.None);
            Assert.Equal((1, 1), index.ChunkStats());
        }

        using (var idxConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            idxConn.Open();
            Assert.Equal(RawIndex.SchemaVersion, idxConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'schema'"));
        }
        using (var vecConn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = VectorsDb, Pooling = false }.ToString()))
        {
            vecConn.Open();
            Assert.Equal("2", vecConn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'schema'"));
        }

        Assert.Equal(captureBytesBefore, File.ReadAllBytes(marks.DatabasePath));
        Assert.Equal("2026-12-10T09:00:00.000Z", marks.ReadRuns()["claude"].LastOkAt);
    }

    [Fact]
    public void Raw_locate_lines_and_relevance_sorts_return_same_matching_turn_set()
    {
        const string id = "workstation/claude/2026-12/locate-modes";
        var lines = new List<string>
        {
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Locate modes","cwd":"/work/my-app"}""",
        };
        for (var i = 0; i < 30; i++)
        {
            var hit = i is 4 or 17 or 25 ? " checkpoint_marker" : "";
            var extra = i == 17 ? " checkpoint_marker checkpoint_marker" : "";
            lines.Add(string.Create(CultureInfo.InvariantCulture, $$"""{"ts":"2026-12-10T09:{{i:D2}}:00Z","role":"user","text":"Turn {{i}}{{hit}}{{extra}} discussion."}"""));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $$"""{"ts":"2026-12-10T09:{{i:D2}}:10Z","role":"assistant","text":"Reply to turn {{i}}."}"""));
        }
        WriteTranscript(id, lines);

        using var index = new RawIndex(IndexDb, RawDir, null);
        var search = new RawSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null),
            time: _home.Clock);

        var byLines = search.LocateRaw(id, "checkpoint_marker", limit: 10, sort: "lines");
        var byRel = search.LocateRaw(id, "checkpoint_marker", limit: 10, sort: "relevance");

        Assert.Equal(3, byLines.Items.Count);
        Assert.Equal(3, byRel.Items.Count);
        Assert.Equal(
            byLines.Items.Select(x => (x.LineFrom, x.LineTo)).OrderBy(x => x.LineFrom).ToList(),
            byRel.Items.Select(x => (x.LineFrom, x.LineTo)).OrderBy(x => x.LineFrom).ToList());
        // Lines sort is ascending by line number; relevance sort puts the 3x-hit turn (index 17 -> line 36) first.
        Assert.True(byLines.Items[0].LineFrom < byLines.Items[1].LineFrom && byLines.Items[1].LineFrom < byLines.Items[2].LineFrom);
        Assert.Equal(byLines.Items[1].LineFrom, byRel.Items[0].LineFrom);
    }
}
