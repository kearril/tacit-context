using TacitContext.Core.Index;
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Unconfigured_models_report_not_configured_notes_and_skip_unconfigured_calls(bool hasEmbedding, bool hasDecision)
    {
        Page("valkey", "Valkey", "Session cache", "Use Valkey for the session cache.");
        Transcript("workstation/claude/2026-10/s1", ("user", "Use Valkey for the session cache."));
        await Index();

        var embedCalls = 0;
        var decideCalls = 0;
        var search = new ContextSearch(
            _index,
            (texts, ct) =>
            {
                embedCalls++;
                return texts is ["semanticprobe"]
                    ? EmbedAsync(["Use Valkey for the session cache."], ct)
                    : EmbedAsync(texts, ct);
            },
            (state, instructions, options, ct) =>
            {
                decideCalls++;
                _answer = Answer(0.05, ("Valkey", 0.95));
                return DecideAsync(state, instructions, options, ct);
            },
            hasEmbedding: hasEmbedding,
            hasDecision: hasDecision);

        var pages = await search.SearchPagesAsync("session cache", 5, CancellationToken.None);
        var raw = await search.SearchRawAsync("session cache", 5, CancellationToken.None);

        Assert.Single(pages.Items);
        Assert.Single(raw.Items);
        Assert.Equal(hasEmbedding ? 2 : 0, embedCalls);
        Assert.Equal(hasDecision ? 2 : 0, decideCalls);

        var expectedNotes = new List<string>();
        if (!hasEmbedding)
            expectedNotes.Add(ContextSearch.FullTextOnlyNotConfigured);
        if (!hasDecision)
            expectedNotes.Add(ContextSearch.UnrankedNotConfigured);
        Assert.Equal(expectedNotes, pages.Notes);
        Assert.Equal(expectedNotes, raw.Notes);
        Assert.Equal(hasDecision, pages.Items[0].Probability.HasValue);
        Assert.Equal(hasDecision, raw.Items[0].Probability.HasValue);

        if (hasEmbedding)
        {
            // FTS5 returns zero hits for "semanticprobe"; hits must come from vector recall.
            var vectorPages = await search.SearchPagesAsync("semanticprobe", 5, CancellationToken.None);
            var vectorRaw = await search.SearchRawAsync("semanticprobe", 5, CancellationToken.None);

            Assert.Equal("valkey", Assert.Single(vectorPages.Items).Slug);
            Assert.Single(vectorRaw.Items);
            Assert.Equal(4, embedCalls);
            Assert.Equal(expectedNotes, vectorPages.Notes);
            Assert.Equal(expectedNotes, vectorRaw.Notes);
            Assert.Equal(hasDecision, vectorPages.Items[0].Probability.HasValue);
            Assert.Equal(hasDecision, vectorRaw.Items[0].Probability.HasValue);
        }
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
        Assert.NotNull(item.ShortId);
        Assert.Contains($"1. raw:{item.ShortId}#L1-1", answer.Render(), StringComparison.Ordinal);
        Assert.Contains("workstation/claude", answer.Render(), StringComparison.Ordinal);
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
        Assert.NotNull(hit.ShortId);
        Assert.Contains($"raw:{hit.ShortId}#L2-3", byTitle.Render(), StringComparison.Ordinal);
        Assert.Contains("workstation/omp", byTitle.Render(), StringComparison.Ordinal);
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
        var singleDay = search.FindRaw("cache_key", 5, new RawFindOptions(Since: "2026-11-05", Until: "2026-11-05"));
        Assert.Equal(["box-a/claude/2026-11/old"], singleDay.Items.Select(item => item.Source));
        Assert.Equal(0, embedCalls);
        Assert.Equal(0, decideCalls);
        Assert.Empty(singleDay.Notes);
        Assert.Null(singleDay.Items[0].Probability);

        // --cwd handles backslash normalization and literal underscore (does NOT treat '_' as SQL LIKE wildcard).
        var byCwd = search.FindRaw("cache_key", 5, new RawFindOptions(Cwd: @"WORK\my_app"));
        Assert.Equal(2, byCwd.TotalMatches);
        var noWildcard = search.FindRaw("cache_key", 5, new RawFindOptions(Cwd: "myXapp"));
        Assert.Empty(noWildcard.Items);
        Assert.Equal([ContextSearch.FindZeroMatchesAndHint], noWildcard.Notes);
        Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAndHint}\n", noWildcard.Render());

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
        Assert.Throws<TacitException>(() => search.FindRaw("cache_key", 5, new RawFindOptions(Since: "5m")));
        Assert.Throws<TacitException>(() => search.FindRaw("cache_key", 5, new RawFindOptions(Since: "2026-11-10", Until: "2026-11-09")));
    }

    [Fact]
    public void Raw_find_groups_per_session_in_sql_and_defaults_limit_to_ten()
    {
        // One huge session with 35 matching chunks + 11 distinct sessions = 12 sessions total.
        var bigTurns = Enumerable.Range(1, 35)
            .Select(n => ("user", $"unique_find_token chunk {n} " + new string('z', 1100)))
            .ToArray();
        Transcript("workstation/claude/2026-11/big", bigTurns);
        for (var i = 1; i <= 11; i++)
            Transcript($"workstation/claude/2026-11/s{i:D2}", ("user", $"unique_find_token small session {i}"));
        _index.SyncAll();

        var defaultLimit = Search.FindRaw("unique_find_token");
        Assert.Equal(10, defaultLimit.Items.Count);
        Assert.Equal(12, defaultLimit.TotalMatches);
        Assert.Contains("Showing 10 of 12 matches (use --limit to see more).", defaultLimit.Render(), StringComparison.Ordinal);

        var limited = Search.FindRaw("unique_find_token", limit: 2);
        Assert.Equal(2, limited.Items.Count);
        Assert.Equal(12, limited.TotalMatches);
    }

    [Fact]
    public void Raw_find_supports_and_or_quoted_phrases_dedup_and_tool_summaries()
    {
        void WriteRaw(string id, string jsonl)
        {
            var path = Path.Combine(Raw, id + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, jsonl);
        }

        WriteRaw("workstation/claude/2026-11/only-a", """
            {"ts":"2026-11-01T10:00:00Z","role":"user","text":"alpha appears alone here."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/only-b", """
            {"ts":"2026-11-02T10:00:00Z","role":"user","text":"beta appears alone here."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/both-body", """
            {"ts":"2026-11-03T10:00:00Z","role":"user","text":"alpha and beta appear together in dialogue."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/title-and-tool", """
            {"ts":"2026-11-04T10:00:00Z","role":"meta","title":"alpha investigation"}
            {"ts":"2026-11-04T10:00:00Z","role":"user","text":"Inspect service state."}
            {"ts":"2026-11-04T10:00:05Z","role":"tool","summary":"bash: systemctl status beta-daemon"}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/phrase-adjacent", """
            {"ts":"2026-11-05T10:00:00Z","role":"user","text":"Got connection refused on port 8080."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/phrase-split", """
            {"ts":"2026-11-06T10:00:00Z","role":"user","text":"The connection was unexpectedly refused on port 8080."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/alpha-heavy", """
            {"ts":"2026-11-01T08:00:00Z","role":"user","text":"alpha alpha alpha alpha beta."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/beta-heavy", """
            {"ts":"2026-11-01T09:00:00Z","role":"user","text":"alpha beta beta beta beta beta."}
            """ + "\n");
        _index.SyncAll();

        // Default AND matches chunks containing both terms (including title + tool summary).
        var andHits = Search.FindRaw("alpha beta");
        Assert.Equal(
            [
                "workstation/claude/2026-11/title-and-tool",
                "workstation/claude/2026-11/both-body",
                "workstation/claude/2026-11/beta-heavy",
                "workstation/claude/2026-11/alpha-heavy",
            ],
            andHits.Items.Select(item => item.Source));

        // --any switches to OR across clauses.
        var anyHits = Search.FindRaw("alpha beta", options: new RawFindOptions(Any: true));
        Assert.Equal(6, anyHits.TotalMatches);
        Assert.Contains("workstation/claude/2026-11/only-a", anyHits.Items.Select(item => item.Source));
        Assert.Contains("workstation/claude/2026-11/only-b", anyHits.Items.Select(item => item.Source));

        // Tool-only keyword matches even though body folds tools to [1 tool].
        var toolHit = Search.FindRaw("systemctl");
        Assert.Equal(["workstation/claude/2026-11/title-and-tool"], toolHit.Items.Select(item => item.Source));

        // Closed double-quoted phrases require adjacent tokens.
        var phraseHit = Search.FindRaw("\"connection refused\" port");
        Assert.Equal(["workstation/claude/2026-11/phrase-adjacent"], phraseHit.Items.Select(item => item.Source));

        // Duplicate clauses are deduplicated so relevance ranking matches the single-occurrence query.
        var deduped = Search.FindRaw("alpha alpha beta", options: new RawFindOptions(Sort: "relevance"));
        var baseline = Search.FindRaw("alpha beta", options: new RawFindOptions(Sort: "relevance"));
        Assert.Equal(baseline.Items.Select(item => item.Source), deduped.Items.Select(item => item.Source));
    }

    [Fact]
    public void Raw_find_handles_cjk_phrases_mixed_clauses_non_bmp_and_unicode61_edge_chars()
    {
        Transcript("workstation/claude/2026-11/cjk-exact", ("user", "今天把我的账号封掉了，太突然了。"));
        Transcript("workstation/claude/2026-11/cjk-split", ("user", "先说封掉的原因，后面又说掉了链子。"));
        Transcript("workstation/claude/2026-11/mixed-both", ("user", "排查 oMLX 显存占用问题，定位 oMLX 的 显存 泄漏。"));
        Transcript("workstation/claude/2026-11/mixed-only-omlx", ("user", "单纯讨论 oMLX 启动参数。"));
        Transcript("workstation/claude/2026-11/only-proxy", ("user", "配置本地 proxy 端口，测试 中 文 空格，以及 a 锁定了。"));
        Transcript("workstation/claude/2026-11/only-wen", ("user", "这里只有 文 没有前面的字。"));
        Transcript("workstation/claude/2026-11/non-bmp", ("user", "测试扩展汉字 𠮷 检索。"));
        _index.SyncAll();

        // 3+ char CJK matches as adjacent bigram phrase, rejecting separated occurrences.
        Assert.Equal(["workstation/claude/2026-11/cjk-exact"], Search.FindRaw("封掉了").Items.Select(i => i.Source));

        // Single CJK char prefix still matches (unquoted and quoted).
        Assert.Contains("workstation/claude/2026-11/cjk-exact", Search.FindRaw("封").Items.Select(i => i.Source));
        Assert.Contains("workstation/claude/2026-11/cjk-exact", Search.FindRaw("\"封\"").Items.Select(i => i.Source));

        // Quoted phrases containing CJK runs align with ForIndex trailing chars and single-char CJK tokens.
        Assert.Equal(["workstation/claude/2026-11/mixed-both"], Search.FindRaw("\"排查 oMLX\"").Items.Select(i => i.Source));
        Assert.Equal(["workstation/claude/2026-11/mixed-both"], Search.FindRaw("\"显存 泄漏\"").Items.Select(i => i.Source));
        Assert.Equal(["workstation/claude/2026-11/mixed-both"], Search.FindRaw("\"oMLX 的 显存\"").Items.Select(i => i.Source));
        Assert.Equal(["workstation/claude/2026-11/only-proxy"], Search.FindRaw("\"中 文\"").Items.Select(i => i.Source));
        Assert.Equal(["workstation/claude/2026-11/only-proxy"], Search.FindRaw("\"a 锁\"").Items.Select(i => i.Source));

        // Non-BMP Han character matches cleanly.
        Assert.Equal(["workstation/claude/2026-11/non-bmp"], Search.FindRaw("𠮷").Items.Select(i => i.Source));

        // Adjacent Latin+CJK keeps internal AND even under --any.
        Assert.Equal(["workstation/claude/2026-11/mixed-both"], Search.FindRaw("oMLX显存").Items.Select(i => i.Source));
        var anyMixed = Search.FindRaw("oMLX显存 proxy", options: new RawFindOptions(Any: true));
        Assert.Equal(
            ["workstation/claude/2026-11/mixed-both", "workstation/claude/2026-11/only-proxy"],
            anyMixed.Items.Select(i => i.Source).OrderBy(s => s, StringComparer.Ordinal));

        // Lm modifier characters (e.g. 々) skipped by unicode61 must not poison AND queries.
        var withModifier = Search.FindRaw("oMLX 々");
        Assert.Equal(2, withModifier.TotalMatches);
        Assert.Contains("workstation/claude/2026-11/mixed-both", withModifier.Items.Select(i => i.Source));
    }

    [Fact]
    public void Raw_find_handles_special_chars_and_adds_actionable_zero_hit_hints()
    {
        // Empty index returns No matching transcripts with the AND zero-match hint.
        var emptyIndex = Search.FindRaw("anything");
        Assert.Empty(emptyIndex.Items);
        Assert.Equal(0, emptyIndex.TotalMatches);
        Assert.Equal([ContextSearch.FindZeroMatchesAndHint], emptyIndex.Notes);
        Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAndHint}\n", emptyIndex.Render());

        Transcript("workstation/claude/2026-11/s1", ("user", "omlx daemon running cleanly."));
        _index.SyncAll();

        // Control chars (including NUL) match cleanly with no zero-hit hint.
        var withNul = Search.FindRaw("omlx\u0000");
        Assert.Equal(["workstation/claude/2026-11/s1"], withNul.Items.Select(i => i.Source));
        Assert.Empty(withNul.Notes);

        // Punctuation-only queries without indexable terms get the no-indexable-terms hint.
        foreach (var nonIndexable in new[] { "---", "!@#", "\"", "*" })
        {
            var answer = Search.FindRaw(nonIndexable);
            Assert.Empty(answer.Items);
            Assert.Equal(0, answer.TotalMatches);
            Assert.Equal([ContextSearch.FindNoIndexableTermsHint], answer.Notes);
            Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindNoIndexableTermsHint}\n", answer.Render());
        }

        // Unmatched terms, FTS5 reserved keywords and quote/wildcard mixes never throw and carry the AND hint.
        foreach (var tricky in new[] { "foo\"bar", "foo*", "AND", "OR", "NOT", "NEAR", "unmatchedterm" })
        {
            var answer = Search.FindRaw(tricky);
            Assert.Empty(answer.Items);
            Assert.Equal(0, answer.TotalMatches);
            Assert.Equal([ContextSearch.FindZeroMatchesAndHint], answer.Notes);
            Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAndHint}\n", answer.Render());
        }

        // --any zero match omits the redundant --any suggestion.
        var anyZero = Search.FindRaw("unmatchedterm another", options: new RawFindOptions(Any: true));
        Assert.Empty(anyZero.Items);
        Assert.Equal(0, anyZero.TotalMatches);
        Assert.Equal([ContextSearch.FindZeroMatchesAnyHint], anyZero.Notes);
        Assert.DoesNotContain("--any", anyZero.Notes[0], StringComparison.Ordinal);
        Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAnyHint}\n", anyZero.Render());

        // Prefilter zero match also includes the zero-match hint.
        var prefilterZero = Search.FindRaw("omlx", options: new RawFindOptions(Machine: "nonexistent"));
        Assert.Empty(prefilterZero.Items);
        Assert.Equal([ContextSearch.FindZeroMatchesAndHint], prefilterZero.Notes);
        Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAndHint}\n", prefilterZero.Render());

        // Huge single-clause phrase (>1000 distinct terms) stays within SQLite's expression depth limit.
        var hugePhrase = "\"" + string.Join(' ', Enumerable.Range(0, 1100).Select(i => $"tok{i}")) + "\"";
        var hugeAnswer = Search.FindRaw(hugePhrase);
        Assert.Empty(hugeAnswer.Items);
        Assert.Equal([ContextSearch.FindZeroMatchesAndHint], hugeAnswer.Notes);
        Assert.Equal($"No matching transcripts.\n\n{ContextSearch.FindZeroMatchesAndHint}\n", hugeAnswer.Render());
    }

    [Fact]
    public void Raw_find_prefers_body_hits_over_title_only_tail_chunks_and_honors_sort_and_validation_order()
    {
        void WriteRaw(string id, string jsonl)
        {
            var path = Path.Combine(Raw, id + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, jsonl);
        }

        // Long session whose title has "oMLX 显存": chunk 0 discusses it in a long body, while tail chunk is a tiny
        // non-matching sign-off that would otherwise win BM25 length normalization via the injected title.
        var filler = new string('x', 1100);
        WriteRaw("workstation/claude/2026-11/long-title", $$"""
            {"ts":"2026-11-10T10:00:00Z","role":"meta","title":"排查 oMLX 显存泄漏"}
            {"ts":"2026-11-10T10:00:00Z","role":"user","text":"帮我看看 oMLX 显存为什么一直涨 {{filler}}"}
            {"ts":"2026-11-10T10:05:00Z","role":"assistant","text":"好的，已提交"}
            """ + "\n");

        // Older high-frequency session vs newer single-mention session vs undated session.
        WriteRaw("workstation/claude/2026-11/old-frequent", """
            {"ts":"2026-11-01T10:00:00Z","role":"user","text":"rankprobe rankprobe rankprobe rankprobe rankprobe."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/new-once", """
            {"ts":"2026-11-20T10:00:00Z","role":"user","text":"Single rankprobe mention in latest session."}
            """ + "\n");
        WriteRaw("workstation/claude/2026-11/undated", """
            {"role":"user","text":"rankprobe in undated transcript."}
            """ + "\n");

        // Session with two identical-length chunks mentioning the same term so BM25 ties: both sort modes pick newer ordinal.
        var pad = new string('a', 1150);
        WriteRaw("workstation/claude/2026-11/tie-chunks", $$"""
            {"ts":"2026-11-12T10:00:00Z","role":"user","text":"tieprobe first {{pad}}"}
            {"ts":"2026-11-12T10:05:00Z","role":"user","text":"tieprobe later {{pad}}"}
            """ + "\n");
        _index.SyncAll();

        var bodyFirst = Search.FindRaw("oMLX 显存");
        var chosen = Assert.Single(bodyFirst.Items);
        Assert.Equal(2, chosen.LineFrom);
        Assert.Contains("一直涨", chosen.Match, StringComparison.Ordinal);

        var recent = Search.FindRaw("rankprobe");
        Assert.Equal(
            [
                "workstation/claude/2026-11/new-once",
                "workstation/claude/2026-11/old-frequent",
                "workstation/claude/2026-11/undated",
            ],
            recent.Items.Select(i => i.Source));

        var recentUpper = Search.FindRaw("rankprobe", options: new RawFindOptions(Sort: "RECENT"));
        Assert.Equal(recent.Items.Select(i => i.Source), recentUpper.Items.Select(i => i.Source));

        var relevance = Search.FindRaw("rankprobe", options: new RawFindOptions(Sort: "relevance"));
        Assert.Equal("workstation/claude/2026-11/old-frequent", relevance.Items[0].Source);

        var tieRecent = Assert.Single(Search.FindRaw("tieprobe", options: new RawFindOptions(Sort: "recent")).Items);
        var tieRelevance = Assert.Single(Search.FindRaw("tieprobe", options: new RawFindOptions(Sort: "relevance")).Items);
        Assert.Equal(2, tieRecent.LineFrom);
        Assert.Equal(tieRecent.LineFrom, tieRelevance.LineFrom);

        // Invalid sort fails even on punctuation-only queries (validation runs before short-circuits).
        foreach (var badSort in new[] { "", "   ", "foo" })
        {
            var ex = Assert.Throws<TacitException>(() => Search.FindRaw("---", options: new RawFindOptions(Sort: badSort)));
            Assert.Equal(TacitError.RequestInvalid, ex.Error);
            Assert.Contains("recent", ex.Message, StringComparison.Ordinal);
            Assert.Contains("relevance", ex.Message, StringComparison.Ordinal);
        }
        Assert.Throws<ArgumentException>(() => Search.FindRaw("---", limit: 0));
        Assert.Throws<TacitException>(() => Search.FindRaw("---", options: new RawFindOptions(Since: "bad")));
    }

    [Fact]
    public void Raw_find_excerpts_pick_multi_term_overlap_quoted_phrases_separator_subwords_and_tool_placeholders()
    {
        void WriteRaw(string id, string jsonl)
        {
            var path = Path.Combine(Raw, id + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, jsonl);
        }

        // Multi-term overlap: "alpha" appears alone at the start, while "alpha" + "beta" co-occur near the end.
        Transcript("workstation/claude/2026-11/multi-overlap",
            ("user", "alpha at start " + new string('x', 500) + " later alpha meets beta right here " + new string('y', 100)));

        // Single quoted phrase: "connection" appears alone at the start, while "connection refused" appears near the end.
        Transcript("workstation/claude/2026-11/single-quoted",
            ("user", "connection opened early " + new string('x', 500) + " then hit connection refused on socket " + new string('y', 100)));

        // Separator subword fallback with a leading 1-char prefix: "a-record dns" must anchor on "a_record" + "dns", not early "a"s.
        Transcript("workstation/claude/2026-11/short-prefix-subword",
            ("user", string.Concat(Enumerable.Repeat("a filler word ", 40)) + " updated a_record for dns lookup " + new string('y', 100)));

        // Separator subword fallback: "--sort" matches "sort" near the end; "foo-bar" matches "foo_bar" near the end.
        Transcript("workstation/claude/2026-11/tail-sort",
            ("user", new string('x', 500) + " configure the sort behavior here"));
        Transcript("workstation/claude/2026-11/tail-underscore",
            ("user", new string('x', 500) + " updated foo_bar module cleanly"));

        // Tool-only match anchors to [N tools] placeholder near the end when dialogue body lacks the query term.
        WriteRaw("workstation/claude/2026-11/tool-only-tail", $$"""
            {"ts":"2026-11-15T10:00:00Z","role":"user","text":"{{new string('x', 500)}}"}
            {"ts":"2026-11-15T10:00:01Z","role":"tool","summary":"bash: systemctl status app"}
            {"ts":"2026-11-15T10:00:02Z","role":"tool","summary":"read: /etc/systemd/system/app.service"}
            {"ts":"2026-11-15T10:00:03Z","role":"tool","summary":"bash: journalctl -u app"}
            {"ts":"2026-11-15T10:00:04Z","role":"assistant","text":"Checked service status."}
            """ + "\n");
        _index.SyncAll();

        var multiHit = Assert.Single(Search.FindRaw("alpha beta").Items);
        Assert.Contains("alpha meets beta", multiHit.Match, StringComparison.Ordinal);

        var quotedHit = Assert.Single(Search.FindRaw("\"connection refused\"").Items);
        Assert.Contains("connection refused", quotedHit.Match, StringComparison.Ordinal);

        var prefixHit = Assert.Single(Search.FindRaw("a-record dns").Items);
        Assert.Contains("a_record for dns", prefixHit.Match, StringComparison.Ordinal);

        var sortHit = Assert.Single(Search.FindRaw("--sort").Items);
        Assert.Contains("sort behavior", sortHit.Match, StringComparison.Ordinal);

        var underscoreHit = Assert.Single(Search.FindRaw("foo-bar").Items);
        Assert.Contains("foo_bar", underscoreHit.Match, StringComparison.Ordinal);

        var toolHit = Assert.Single(Search.FindRaw("systemctl").Items);
        Assert.Contains("[3 tools]", toolHit.Match, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Query_prefix_applies_only_to_search_query_embeddings()
    {
        Page("guide", "Deploy Guide", "Summary", "Deployment uses blue-green rollout.");
        Transcript("workstation/claude/2026-12/s1",
            ("user", "How does blue-green rollout work?"),
            ("assistant", "Traffic shifts after health checks pass."));

        var indexedTexts = new List<string>();
        _index.SyncAll();
        await _index.FillVectorsAsync((texts, ct) =>
        {
            indexedTexts.AddRange(texts);
            return EmbedAsync(texts, ct);
        }, CancellationToken.None);

        const string prefix = "Instruct: Retrieve passages\nQuery: ";
        var embeddedQueries = new List<string>();
        var decisionStates = new List<string>();
        var search = new ContextSearch(
            _index,
            (texts, ct) =>
            {
                embeddedQueries.AddRange(texts);
                return EmbedAsync(texts, ct);
            },
            (state, instructions, options, ct) =>
            {
                decisionStates.Add(state);
                return DecideAsync(state, instructions, options, ct);
            },
            queryPrefix: prefix);

        _answer = Answer(0.05, ("blue-green", 0.95));
        await search.SearchPagesAsync("blue-green rollout", 5, CancellationToken.None);
        await search.SearchRawAsync("blue-green rollout", 5, CancellationToken.None);

        Assert.All(indexedTexts, text => Assert.DoesNotContain(prefix, text, StringComparison.Ordinal));
        Assert.Equal([prefix + "blue-green rollout", prefix + "blue-green rollout"], embeddedQueries);
        Assert.Equal(["blue-green rollout", "blue-green rollout"], decisionStates);
    }
}
