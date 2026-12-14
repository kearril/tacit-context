using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class ContextSearchTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly SearchIndex _index;
    private readonly List<IReadOnlyDictionary<string, string>> _asked = [];
    private Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, double>?> _answer = _ => null;
    private bool _embedDown;

    public ContextSearchTests() => _index = new SearchIndex(_home.PathFor("cache/index.db"), Context, Raw, "stub-embed");

    public void Dispose()
    {
        _index.Dispose();
        _home.Dispose();
    }

    private string Context => _home.PathFor("context");
    private string Raw => _home.PathFor("raw");

    private ContextSearch Search => new(_index, EmbedAsync, DecideAsync);

    private Task<float[][]?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken _) =>
        Task.FromResult<float[][]?>(_embedDown ? null : texts.Select(text =>
        {
            var vector = new float[64];
            foreach (var word in text.ToLowerInvariant().Split([' ', '\n', '.', ',', ':'], StringSplitOptions.RemoveEmptyEntries))
                vector[(word.GetHashCode(StringComparison.Ordinal) & 0x7fffffff) % 64] += 1;
            return vector;
        }).ToArray());

    private Task<IReadOnlyDictionary<string, double>?> DecideAsync(string state, string instructions, IReadOnlyDictionary<string, string> options, CancellationToken _)
    {
        _asked.Add(options);
        return Task.FromResult(_answer(options));
    }

    // Gives each option whose text contains a marker its probability, the rest 0, and "none" what is left.
    private static Func<IReadOnlyDictionary<string, string>, IReadOnlyDictionary<string, double>?> Answer(double none, params (string Marker, double P)[] picks) =>
        options =>
        {
            var result = options.Keys.ToDictionary(key => key, _ => 0.0);
            result["none"] = none;
            foreach (var (marker, p) in picks)
                result[options.First(option => option.Key != "none" && option.Value.Contains(marker, StringComparison.Ordinal)).Key] = p;
            return result;
        };

    private void Page(string slug, string title, string summary, string body, string? updated = "2026-11-01")
    {
        Directory.CreateDirectory(Path.Combine(Context, "pages"));
        var header = updated is null
            ? $"---\ntitle: {title}\nsummary: {summary}\n---\n\n"
            : $"---\ntitle: {title}\nsummary: {summary}\nupdated: {updated}\n---\n\n";
        File.WriteAllText(Path.Combine(Context, "pages", slug + ".md"), header + body + "\n");
    }

    private void Transcript(string id, params (string Role, string Text)[] turns)
    {
        var path = Path.Combine(Raw, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Concat(turns.Select(turn =>
            $$"""{"ts":"2026-10-30T09:00:00.000Z","role":"{{turn.Role}}","text":"{{turn.Text}}"}""" + "\n")));
    }

    private async Task Index()
    {
        _index.SyncAll();
        await _index.FillVectorsAsync((texts, ct) => EmbedAsync(texts, ct), CancellationToken.None);
    }

    private Task<PageSearchAnswer> SearchPages(string query, int limit = 5) =>
        Search.SearchPagesAsync(query, limit, CancellationToken.None);

    private Task<RawSearchAnswer> SearchRaw(string query, int limit = 5) =>
        Search.SearchRawAsync(query, limit, CancellationToken.None);

    [Fact]
    public async Task Likely_none_returns_no_context()
    {
        Page("valkey", "Valkey", "Session cache engine", "Use Valkey for the session cache.");
        await Index();
        _answer = Answer(0.88, ("Valkey", 0.12));

        var answer = await SearchPages("session cache");

        Assert.Empty(answer.Items);
        Assert.Equal(0, answer.TotalMatches);
        Assert.Equal("No relevant context.\n", answer.Render());
        Assert.Single(_asked);
    }

    [Fact]
    public async Task No_option_reaching_one_percent_returns_no_context()
    {
        Page("valkey", "Valkey", "Session cache engine", "Use Valkey for the session cache.");
        Page("backup", "Backups", "Nightly cache snapshot", "Snapshot the session cache nightly.");
        await Index();
        _answer = Answer(0.40, ("Valkey", 0.005), ("Snapshot", 0.009));

        Assert.Empty((await SearchPages("session cache")).Items);
    }

    [Fact]
    public async Task Kept_pages_render_compact_cards_in_probability_order_without_truncation_notice()
    {
        Page("valkey", "Valkey", "Session cache engine", "Use Valkey for the session cache.");
        Page("backup", "Backups", "Nightly cache snapshot", "Snapshot the session cache nightly.");
        Page("eviction", "Eviction", "Eviction policy", "The session cache evicts with allkeys-lru.");
        await Index();
        _answer = Answer(0.02, ("Snapshot", 0.94), ("Valkey", 0.03));

        var answer = await SearchPages("session cache");

        Assert.Equal(["backup", "valkey"], answer.Items.Select(item => item.Slug));
        Assert.Equal(2, answer.TotalMatches);
        Assert.Equal([0.94, 0.03], answer.Items.Select(item => item.Probability!.Value));
        Assert.Equal(
            "1. pages/backup.md#L7-7  (2026-11-01)  Backups\n"
            + "   Summary: Nightly cache snapshot\n"
            + "   Match: Snapshot the session cache nightly.\n\n"
            + "2. pages/valkey.md#L7-7  (2026-11-01)  Valkey\n"
            + "   Summary: Session cache engine\n"
            + "   Match: Use Valkey for the session cache.\n",
            answer.Render());
        // Decision options keep the [page <slug>] prefix and include title, summary, and chunk text.
        Assert.Contains(_asked.Single().Values, opt => opt.StartsWith("[page backup] Backups\nNightly cache snapshot\nSnapshot the session cache nightly.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Truncation_notice_appears_when_relevant_matches_exceed_limit()
    {
        for (var i = 1; i <= 7; i++)
            Page($"cache-{i}", $"Cache Note {i}", $"Summary {i}", $"Session cache detail number {i}.");
        await Index();
        _answer = Answer(0.01,
            ("number 1.", 0.25), ("number 2.", 0.20), ("number 3.", 0.15),
            ("number 4.", 0.12), ("number 5.", 0.10), ("number 6.", 0.09), ("number 7.", 0.08));

        var answer = await SearchPages("session cache", limit: 5);

        Assert.Equal(5, answer.Items.Count);
        Assert.Equal(7, answer.TotalMatches);
        Assert.EndsWith("\nShowing 5 of 7 matches (use --limit to see more).\n", answer.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Footer_orders_showing_then_full_text_only_then_unranked()
    {
        for (var i = 1; i <= 7; i++)
            Page($"cache-{i}", $"Cache Note {i}", $"Summary {i}", $"Session cache detail number {i}.");
        await Index();
        _embedDown = true;

        var answer = await SearchPages("session cache", limit: 5);

        Assert.Equal(5, answer.Items.Count);
        Assert.Equal(7, answer.TotalMatches);
        Assert.Equal([ContextSearch.FullTextOnly, ContextSearch.Unranked], answer.Notes);
        Assert.EndsWith(
            "\nShowing 5 of 7 matches (use --limit to see more).\n"
            + "Note: full-text only (embedding model unavailable).\n"
            + "Note: unranked (decision model unavailable).\n",
            answer.Render(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wikilinks_do_not_expand_candidate_pool_and_render_valid_relative_paths()
    {
        Page("incident-a", "Incident A", "Gateway outage", "Outage caused by renewal. See [[incident-a]], [[missing-page]] and [[cert-runbook]].");
        Page("cert-runbook", "Cert runbook", "TLS renewal", "Run certbot renew on the gateway.");
        await Index();
        _embedDown = true;
        _answer = Answer(0.05, ("Outage", 0.95));

        var answer = await SearchPages("outage");

        // Only incident-a matched the query; cert-runbook was NOT injected into the decision options via graph expansion.
        Assert.DoesNotContain(_asked.Single().Values, opt => opt.StartsWith("[page cert-runbook]", StringComparison.Ordinal));
        var hit = Assert.Single(answer.Items);
        Assert.Equal(["pages/cert-runbook.md"], hit.Links);
        Assert.Contains("   Links: pages/cert-runbook.md\n", answer.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_page_chunk_reports_real_line_range_and_match_window()
    {
        var filler = string.Join('\n', Enumerable.Range(1, 35).Select(n => $"Filler paragraph line {n} with extra text about general configuration topics."));
        var targetSection = "## Recovery\n" + new string('a', 300) + " dead-letter queue replay command " + new string('b', 300);
        Page("long-guide", "Long Guide", "Operations handbook", "## Intro\n" + filler + "\n\n" + targetSection);
        await Index();
        _answer = Answer(0.05, ("dead-letter", 0.95));

        var answer = await SearchPages("dead-letter queue");

        var hit = Assert.Single(answer.Items);
        Assert.True(hit.LineFrom > 40, $"Expected LineFrom > 40, got {hit.LineFrom}");
        Assert.Contains("dead-letter queue replay command", hit.Match, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', hit.Match);
        Assert.StartsWith("...", hit.Match, StringComparison.Ordinal);
        Assert.EndsWith("...", hit.Match, StringComparison.Ordinal);
    }

    [Fact]
    public void Match_excerpt_falls_back_to_chunk_start_on_pure_semantic_hit_and_keeps_short_chunks_whole()
    {
        var longChunk = "Opening sentence about connection pooling.\n\n" + new string('x', 400);
        var semantic = ContextSearch.MatchExcerpt(longChunk, "completely unrelated terms");
        Assert.StartsWith("Opening sentence about connection pooling.", semantic, StringComparison.Ordinal);
        Assert.EndsWith("...", semantic, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', semantic);

        var shortChunk = "Short line one.\n\nShort line two.";
        Assert.Equal("Short line one. Short line two.", ContextSearch.MatchExcerpt(shortChunk, "unrelated"));
    }

    [Fact]
    public async Task Pages_and_raw_pipelines_are_strictly_isolated()
    {
        Page("only-page", "Page Only", "Page summary", "AlphaKeyword lives strictly in pages.");
        Transcript("workstation/claude/2026-10/s1", ("user", "BetaKeyword lives strictly in raw transcripts."));
        await Index();
        _embedDown = true;
        _answer = Answer(0.05);

        Assert.Empty((await SearchPages("BetaKeyword")).Items);
        Assert.Empty((await SearchRaw("AlphaKeyword")).Items);
    }

    [Fact]
    public async Task Undated_page_is_searchable_and_renders_without_date_parentheses()
    {
        Page("bare", "Bare Page", "Minimal note", "Outage notes.", updated: null);
        await Index();
        _answer = Answer(0.1, ("Outage", 0.9));

        var rendered = (await SearchPages("outage")).Render();

        Assert.StartsWith("1. pages/bare.md#L6-6  Bare Page\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("()", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_hits_skip_the_decision_model()
    {
        Page("valkey", "Valkey", "Session cache", "Use Valkey for the session cache.");
        _index.SyncAll();
        _embedDown = true;

        var answer = await SearchPages("kubernetes");

        Assert.Empty(answer.Items);
        Assert.Empty(_asked);
        Assert.Equal("No relevant context.\n\nNote: full-text only (embedding model unavailable).\n", answer.Render());
    }

    [Fact]
    public async Task Embedding_model_down_searches_full_text_and_still_ranks()
    {
        Page("valkey", "Valkey", "Session cache", "Use Valkey for the session cache.");
        await Index();
        _embedDown = true;
        _answer = Answer(0.1, ("Valkey", 0.9));

        var answer = await SearchPages("session cache");

        Assert.Equal("valkey", Assert.Single(answer.Items).Slug);
        Assert.Equal([ContextSearch.FullTextOnly], answer.Notes);
        Assert.EndsWith("Note: full-text only (embedding model unavailable).\n", answer.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decision_model_gets_the_whole_transcript_chunk()
    {
        var filler = string.Join(' ', Enumerable.Range(1, 110).Select(n => $"word{n:000}"));
        var fact = "the staging database password rotates every friday";
        Transcript("workstation/claude/2026-10/s1", ("user", "rotation question " + filler + " " + fact));
        await Index();
        _answer = Answer(0.05, ("rotates every friday", 0.9));

        var answer = await SearchRaw("rotation question");

        var option = _asked.Single().Values.Single(text => text.StartsWith("[raw ", StringComparison.Ordinal));
        Assert.True(option.IndexOf(fact, StringComparison.Ordinal) > 900, option.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var item = Assert.Single(answer.Items);
        Assert.EndsWith(fact, item.ChunkText, StringComparison.Ordinal);
        Assert.Contains("1. raw:workstation/claude/2026-10/s1#L1-1", answer.Render(), StringComparison.Ordinal);
        Assert.Contains("   Match: ", answer.Render(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("  ", 5)]
    [InlineData("cache", 0)]
    [InlineData("cache", -1)]
    public async Task Invalid_query_is_refused_before_any_model_call(string query, int limit)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => SearchPages(query, limit));
        await Assert.ThrowsAsync<ArgumentException>(() => SearchRaw(query, limit));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task Transcript_meta_title_and_project_name_are_searchable_and_lines_start_past_meta()
    {
        var path = Path.Combine(Raw, "workstation", "omp", "2026-12", "s1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """
            {"ts":"2026-12-01T09:00:00.000Z","role":"meta","title":"Aurora shader calibration","cwd":"~/projects/helios-engine"}
            {"ts":"2026-12-01T09:00:00.000Z","role":"user","text":"The lighting curve looks flat on high-DPI displays."}
            {"ts":"2026-12-01T09:01:00.000Z","role":"assistant","text":"Switched the tone curve to sRGB."}
            """ + "\n");
        await Index();
        _answer = Answer(0.05, ("lighting curve", 0.95));

        var byTitle = await SearchRaw("Aurora shader");
        var byProject = await SearchRaw("helios-engine");

        var hit = Assert.Single(byTitle.Items);
        Assert.Equal("Aurora shader calibration", hit.Title);
        Assert.Equal("helios-engine", hit.Project);
        Assert.Equal(2, hit.LineFrom);
        Assert.Equal(3, hit.LineTo);
        Assert.Contains("workstation/omp | helios-engine] Aurora shader calibration\n", _asked[0]["o1"], StringComparison.Ordinal);
        Assert.Contains("raw:workstation/omp/2026-12/s1#L2-3", byTitle.Render(), StringComparison.Ordinal);
        Assert.Contains("Aurora shader calibration", byTitle.Render(), StringComparison.Ordinal);
        Assert.Single(byProject.Items);
    }

    [Fact]
    public async Task Raw_search_pre_filters_in_sql_short_circuits_empty_set_and_supports_fast_mode()
    {
        var clock = new FixedTime(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        var embedCalls = 0;
        var decideCalls = 0;
        string? lastInstructions = null;
        var search = new ContextSearch(
            _index,
            (texts, ct) => { embedCalls++; return EmbedAsync(texts, ct); },
            (state, instructions, options, ct) =>
            {
                decideCalls++;
                lastInstructions = instructions;
                return DecideAsync(state, instructions, options, ct);
            },
            time: clock);

        void WriteRaw(string id, string jsonl)
        {
            var path = Path.Combine(Raw, id + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, jsonl);
        }

        // Old archive without milliseconds, another machine, Windows-like cwd with underscore, and cross-day session.
        WriteRaw("box-a/claude/2026-11/old", """
            {"ts":"2026-11-05T08:00:00Z","role":"meta","title":"Old cache bug","cwd":"~/work/my_app"}
            {"ts":"2026-11-05T08:00:00Z","role":"user","text":"Why does cache_key miss?"}
            {"ts":"2026-11-05T08:05:00Z","role":"assistant","text":"Old cache_key included timestamp."}
            """ + "\n");
        WriteRaw("box-b/omp/2026-11/recent", """
            {"ts":"2026-11-18T23:50:00Z","role":"meta","title":"New cache fix","cwd":"~/work/my_app"}
            {"ts":"2026-11-18T23:50:00Z","role":"user","text":"Verify cache_key fix across restart."}
            {"ts":"2026-11-19T00:10:00Z","role":"assistant","text":"Confirmed cache_key is now deterministic."}
            """ + "\n");
        WriteRaw("box-a/claude/2026-11/notime", """
            {"role":"user","text":"cache_key without any timestamp."}
            """ + "\n");
        await Index();
        embedCalls = 0;

        // Empty filtered set short-circuits BEFORE EmbedQueryAsync (0 embed & 0 decide calls, 0 notes).
        var empty = await search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Machine: "nonexistent"), CancellationToken.None);
        Assert.Empty(empty.Items);
        Assert.Empty(empty.Notes);
        Assert.Equal(0, embedCalls);
        Assert.Equal(0, decideCalls);

        // --until excludes undated sessions (ended = '') and supports since=D&until=D full-day range.
        var singleDay = await search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Since: "2026-11-05", Until: "2026-11-05", Fast: true), CancellationToken.None);
        Assert.Equal(["box-a/claude/2026-11/old"], singleDay.Items.Select(item => item.Source));
        Assert.Equal(0, embedCalls);
        Assert.Equal(0, decideCalls);
        Assert.Empty(singleDay.Notes);
        Assert.Null(singleDay.Items[0].Probability);

        // --cwd handles backslash normalization and literal underscore (does NOT treat '_' as SQL LIKE wildcard).
        var byCwd = await search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Cwd: @"WORK\my_app", Fast: true), CancellationToken.None);
        Assert.Equal(2, byCwd.TotalMatches);
        var noWildcard = await search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Cwd: "myXapp", Fast: true), CancellationToken.None);
        Assert.Empty(noWildcard.Items);

        // Full pipeline sends cross-day date range and Raw-specific temporal instructions to Decision model.
        _answer = Answer(0.05, ("deterministic", 0.92));
        var full = await search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Machine: "box-b", Since: "3d"), CancellationToken.None);
        var hit = Assert.Single(full.Items);
        Assert.Equal("2026-11-18..2026-11-19", hit.Date);
        Assert.Equal("my_app", hit.Project);
        Assert.Contains("[raw 2026-11-18..2026-11-19 | box-b/omp | my_app] New cache fix\n", _asked.Last()["o1"], StringComparison.Ordinal);
        Assert.Contains("prefer the newer date", lastInstructions, StringComparison.OrdinalIgnoreCase);

        // Invalid/reversed/overflow time ranges are refused with RequestInvalid.
        await Assert.ThrowsAsync<TacitException>(() => search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Since: "5m"), CancellationToken.None));
        await Assert.ThrowsAsync<TacitException>(() => search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Since: "2026-11-10", Until: "2026-11-09"), CancellationToken.None));
        await Assert.ThrowsAsync<TacitException>(() => search.SearchRawAsync("cache_key", 5, new RawSearchOptions(Since: "99999999999999999d"), CancellationToken.None));
    }

    [Fact]
    public async Task Fast_search_groups_per_session_in_sql_without_30_chunk_truncation()
    {
        // One huge session with 35 matching chunks + 3 distinct sessions: fast search must return all 4 distinct sessions.
        var bigTurns = Enumerable.Range(1, 35)
            .Select(n => ("user", $"unique_fast_token chunk {n} " + new string('z', 1100)))
            .ToArray();
        Transcript("workstation/claude/2026-11/big", bigTurns);
        for (var i = 1; i <= 3; i++)
            Transcript($"workstation/claude/2026-11/s{i}", ("user", $"unique_fast_token small session {i}"));
        _index.SyncAll();

        var answer = await Search.SearchRawAsync("unique_fast_token", 2, new RawSearchOptions(Fast: true), CancellationToken.None);

        Assert.Equal(2, answer.Items.Count);
        Assert.Equal(4, answer.TotalMatches);
        Assert.Contains("Showing 2 of 4 matches (use --limit to see more).", answer.Render(), StringComparison.Ordinal);
    }
}
