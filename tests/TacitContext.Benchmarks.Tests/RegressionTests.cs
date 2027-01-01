using System.Text.Json;
using System.Text.Json.Nodes;
using TacitContext.Core.Tests;

namespace TacitContext.Benchmarks.Tests;

public sealed class RegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tacit-regress-test-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ModelDouble _models = new();

    public RegressionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        _models.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private string[] Args(params string[] more) =>
    [
        "regress",
        "--embedding-url", _models.EmbeddingUrl.ToString(), "--embedding-model", "double-embedding",
        "--decision-url", _models.DecisionUrl.ToString(), "--decision-model", "double-decision",
        "--cache-dir", Path.Combine(_root, "cache"), "--save", Path.Combine(_root, "report.json"),
        .. more,
    ];

    /// <summary>A decision model that knows the answers: it picks an option matching a target of the query, else none with <paramref name="none"/>.</summary>
    private void Oracle(IReadOnlyDictionary<string, IReadOnlyList<string>> targets, double none = 1.0, IReadOnlyDictionary<string, string>? rawMarkers = null) =>
        _models.Choose = (query, options) =>
        {
            var hit = options.FirstOrDefault(option => targets.GetValueOrDefault(query, []).Any(target =>
                rawMarkers is not null && rawMarkers.TryGetValue(target, out var marker) && option.Value.Contains(marker, StringComparison.Ordinal))).Key;
            // Without a hit, what "none" leaves is spread over the excerpts.
            return options.Keys.ToDictionary(key => key, key =>
                hit is not null ? (key == hit ? 0.95 : 0.0) : key == "none" ? none : (1 - none) / (options.Count - 1));
        };

    private async Task<JsonNode> ReportAsync() => JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_root, "report.json")))!;

    [Fact]
    public void Retired_own_corpus_files_are_removed_while_coding_raw_remains()
    {
        var corpusRoot = Path.Combine(BenchmarkPaths.BenchmarksRoot(), "corpus");
        Assert.False(Directory.Exists(Path.Combine(corpusRoot, "pages")));
        Assert.False(Directory.Exists(Path.Combine(corpusRoot, "raw")));
        Assert.False(File.Exists(Path.Combine(corpusRoot, "queries.yaml")));
        Assert.True(Directory.Exists(Path.Combine(corpusRoot, RegressionRunner.CodingRaw)));
    }

    [Fact]
    public async Task Longmemeval_haystacks_become_transcripts_and_each_threshold_is_reported()
    {
        var datasets = Path.Combine(_root, "datasets");
        Directory.CreateDirectory(datasets);
        await File.WriteAllTextAsync(Path.Combine(datasets, "longmemeval_s_cleaned.json"), """
            [
              {"question_id": "q1", "question_type": "single-session-user", "question": "Which city did I move to last spring?",
               "is_abstention": false, "answer_session_ids": ["s/2"],
               "haystack_session_ids": ["s1", "s/2"], "haystack_dates": ["2023/04/02 (Sun) 10:00", "2023/05/20 (Sat) 22:21"],
               "haystack_sessions": [
                 [{"role": "user", "content": "I baked sourdough bread today."}, {"role": "assistant", "content": "Nice crust!"}],
                 [{"role": "user", "content": "I moved to Lisbon last spring and love the city."}, {"role": "assistant", "content": "Lisbon is lovely."}]
               ]},
              {"question_id": "q2_abs", "question_type": "single-session-user", "question": "What is my dog's name?",
               "answer_session_ids": ["answer_s3_abs"],
               "haystack_session_ids": ["s3"], "haystack_dates": ["2023/06/01 (Thu) 09:00"],
               "haystack_sessions": [[{"role": "user", "content": "My cat is called Miso."}]]}
            ]
            """);
        // Not certain enough of "none" to abstain at 0.9, certain enough at 0.5.
        // Also assert the decision option carries the exact UTC session date (2023-05-20, not 2023-05-01 or a local-tz rollover).
        Oracle(
            new Dictionary<string, IReadOnlyList<string>> { ["Which city did I move to last spring?"] = ["lme/user/2023-05/s_2"] },
            none: 0.6,
            rawMarkers: new Dictionary<string, string> { ["lme/user/2023-05/s_2"] = "[raw 2023-05-20 22:21 | lme/user]" });
        var stderr = new StringWriter();

        var exit = await BenchmarkApp.RunAsync(Args("--datasets", "longmemeval", "--datasets-dir", datasets, "--abstain", "0.5,0.9"), new StringWriter(), stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exit);
        var thresholds = (await ReportAsync())["datasets"]![0]!["thresholds"]!.AsArray();
        Assert.Equal([0.5, 0.9], thresholds.Select(threshold => threshold!["abstain"]!.GetValue<double>()));
        Assert.All(thresholds, threshold => Assert.Equal(1.0, threshold!["overall"]!["hitAt1"]!.GetValue<double>()));
        Assert.Equal(1.0, thresholds[0]!["overall"]!["abstention"]!.GetValue<double>());
        Assert.Equal(0.0, thresholds[1]!["overall"]!["abstention"]!.GetValue<double>());
        Assert.Equal("abstention", thresholds[0]!["queries"]![1]!["category"]!.GetValue<string>());
    }

    private const string Locomo = """
        [
          {"sample_id": "conv-1",
           "conversation": {
             "speaker_a": "Ana", "speaker_b": "Ben",
             "session_1_date_time": "1:56 pm on 8 May, 2023",
             "session_1": [
               {"speaker": "Ana", "dia_id": "D1:1", "text": "I ran a charity race for mental health on Sunday."},
               {"speaker": "Ben", "dia_id": "D1:2", "text": "That's great!", "blip_caption": "a photo of a medal"}
             ],
             "session_2_date_time": "7:00 pm on 3 June, 2023",
             "session_2": [{"speaker": "Ben", "dia_id": "D2:1", "text": "I adopted a puppy named Rex."}],
             "session_3_date_time": "sometime",
             "session_3": [{"speaker": "Ana", "dia_id": "D3:1", "text": "Lost to time."}]
           },
           "qa": [
             {"question": "What race did Ana run?", "answer": "A charity race", "evidence": ["D1:1"], "category": 4},
             {"question": "What did Ben adopt after Ana's race?", "answer": "A puppy", "evidence": ["D1:1", "D2:1"], "category": 1},
             {"question": "What did Ben realize after his charity race?", "evidence": ["D1:1"], "category": 5, "adversarial_answer": "x"},
             {"question": "What was lost?", "answer": "?", "evidence": ["D3:1"], "category": 4},
             {"question": "What is unknown?", "answer": "?", "evidence": [], "category": 3}
           ]}
        ]
        """;

    [Fact]
    public void Locomo_sessions_become_transcripts_and_evidence_becomes_targets()
    {
        var path = Path.Combine(_root, "locomo10.json");
        File.WriteAllText(path, Locomo);

        var (conversations, skipped) = RegressionRunner.LocomoQuestions(path);

        var conversation = Assert.Single(conversations);
        Assert.Equal("conv-1", conversation.Id);
        Assert.Equal(["s1", "s2"], conversation.Haystack.Sessions.Select(session => session.Id));
        Assert.Equal(
            [new DateTimeOffset(2023, 5, 8, 13, 56, 0, TimeSpan.Zero), new DateTimeOffset(2023, 6, 3, 19, 0, 0, TimeSpan.Zero)],
            conversation.Haystack.Sessions.Select(session => session.Timestamp));
        Assert.Equal(("Ben", "That's great! [shares a photo: a photo of a medal]"), conversation.Haystack.Sessions[0].Turns[1]);
        Assert.Equal(
            [
                ("conv-1-q1", "single-hop", "locomo/conv-1/2023-05/s1"),
                ("conv-1-q2", "multi-hop", "locomo/conv-1/2023-05/s1 locomo/conv-1/2023-06/s2"),
                ("conv-1-q3", "adversarial", "locomo/conv-1/2023-05/s1"),
            ],
            conversation.Queries.Select(query => (query.Id, query.Category, string.Join(' ', query.Targets))));
        Assert.All(conversation.Queries, query => Assert.False(query.Negative));
        Assert.Equal(
            [
                "conv-1 session 3: its date 'sometime' is not a LoCoMo date; questions on it are skipped.",
                "conv-1-q4: its evidence names session 3, which has no text.",
                "conv-1-q5: its evidence () names no session.",
            ],
            skipped);
    }

    [Fact]
    public async Task Locomo_questions_of_one_conversation_share_its_haystack()
    {
        var datasets = Path.Combine(_root, "datasets");
        Directory.CreateDirectory(datasets);
        await File.WriteAllTextAsync(Path.Combine(datasets, "locomo10.json"), Locomo);
        Oracle(
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["What race did Ana run?"] = ["locomo/conv-1/2023-05/s1"],
                ["What did Ben adopt after Ana's race?"] = ["locomo/conv-1/2023-06/s2"],
            },
            rawMarkers: new Dictionary<string, string>
            {
                ["locomo/conv-1/2023-05/s1"] = "[raw 2023-05-08 13:56 | locomo/conv-1]",
                ["locomo/conv-1/2023-06/s2"] = "[raw 2023-06-03 19:00 | locomo/conv-1]",
            });
        var stdout = new StringWriter();

        var exit = await BenchmarkApp.RunAsync(Args("--datasets", "locomo", "--datasets-dir", datasets, "--abstain", "0.8"), stdout, new StringWriter());

        Assert.Equal(0, exit);
        Assert.Contains("=== locomo: 3 queries over 1 haystacks ===", stdout.ToString(), StringComparison.Ordinal);
        var queries = (await ReportAsync())["datasets"]![0]!["thresholds"]![0]!["queries"]!.AsArray();
        Assert.Equal("locomo/conv-1/2023-05/s1", queries[0]!["returned"]![0]!.GetValue<string>());
        Assert.Equal("locomo/conv-1/2023-06/s2", queries[1]!["returned"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task A_coding_raw_corpus_with_pages_scope_tag_or_invalid_targets_is_refused()
    {
        var corpus = Path.Combine(_root, "corpus");
        var sessionDir = Path.Combine(corpus, RegressionRunner.CodingRaw, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "s01.jsonl"),
            "{\"ts\":\"2026-10-01T10:00:00.000Z\",\"role\":\"user\",\"text\":\"hello world\"}\n");
        await File.WriteAllTextAsync(Path.Combine(corpus, RegressionRunner.CodingRaw, "queries.yaml"), """
            queries:
              - id: q1
                category: c
                query: old
                scope: pages
                negative: false
                targets:
                  - page: missing
              - id: q2
                query: old
                scope: raw
                negative: false
                targets:
                  - raw: missing/session/2026-10/s99
              - id: q3
                query: old
                scope: raw
                tag: my-app
                negative: true
              - id: q3
                query: older
                negative: true
            """);
        var stderr = new StringWriter();

        var exit = await BenchmarkApp.RunAsync(Args("--datasets", RegressionRunner.CodingRaw, "--corpus", corpus), new StringWriter(), stderr);

        Assert.Equal(1, exit);
        var text = stderr.ToString();
        Assert.Contains("coding-raw queries must use scope: raw (got pages).", text, StringComparison.Ordinal);
        Assert.Contains("each target must be raw: <id>[#L<from>-<to>].", text, StringComparison.Ordinal);
        Assert.Contains("target raw: missing/session/2026-10/s99 is not in the corpus.", text, StringComparison.Ordinal);
        Assert.Contains("q3: tag filters were removed", text, StringComparison.Ordinal);
        Assert.Contains("scope is required and must be raw.", text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_root, "report.json")));
    }

    [Fact]
    public async Task Bad_options_are_refused_before_any_search()
    {
        var stderr = new StringWriter();

        Assert.Equal(1, await BenchmarkApp.RunAsync(Args("--datasets", "own"), new StringWriter(), stderr));
        Assert.Equal(1, await BenchmarkApp.RunAsync(Args("--datasets", "t2"), new StringWriter(), stderr));
        Assert.Equal(1, await BenchmarkApp.RunAsync(Args("--abstain", "1.5"), new StringWriter(), stderr));
        Assert.Equal(1, await BenchmarkApp.RunAsync(Args("--abstain", ","), new StringWriter(), stderr));
        Assert.Equal(1, await BenchmarkApp.RunAsync(Args("--baseline", Path.Combine(_root, "missing.json")), new StringWriter(), stderr));
        Assert.Equal(1, await BenchmarkApp.RunAsync(["regress", "--decision-url", _models.DecisionUrl.ToString()], new StringWriter(), stderr));

        var text = stderr.ToString();
        Assert.Contains("Unknown dataset: own", text, StringComparison.Ordinal);
        Assert.Contains("Unknown dataset: t2", text, StringComparison.Ordinal);
        Assert.Contains("Invalid abstain threshold: 1.5", text, StringComparison.Ordinal);
        Assert.Contains("Give at least one abstain threshold.", text, StringComparison.Ordinal);
        Assert.Contains("missing.json cannot be read", text, StringComparison.Ordinal);
        Assert.Contains("regress needs the embedding and decision endpoints", text, StringComparison.Ordinal);
        Assert.Equal(0, _models.EmbeddingCalls);
    }

    [Fact]
    public async Task A_failed_model_call_is_reported_and_the_search_goes_on_without_it()
    {
        var corpus = Path.Combine(_root, "mini-corpus");
        var sessionDir = Path.Combine(corpus, RegressionRunner.CodingRaw, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "cache-choice.jsonl"),
            """
            {"ts":"2026-10-05T10:00:00.000Z","role":"meta","title":"Cache Choice","cwd":"/repo/my-app"}
            {"ts":"2026-10-05T10:00:01.000Z","role":"user","text":"Should we use SQLite WAL mode for local search?"}
            {"ts":"2026-10-05T10:00:02.000Z","role":"assistant","text":"Yes, use SQLite WAL mode for the local derived index."}
            """);
        await File.WriteAllTextAsync(
            Path.Combine(corpus, RegressionRunner.CodingRaw, "queries.yaml"),
            """
            queries:
              - id: q1
                category: lookup
                query: SQLite WAL
                scope: raw
                negative: false
                targets:
                  - raw: workstation/claude/2026-10/cache-choice
            """);
        var stderr = new StringWriter();

        // Nothing answers there but a 404, which is not retried.
        var exit = await BenchmarkApp.RunAsync(
            Args("--datasets", RegressionRunner.CodingRaw, "--corpus", corpus, "--abstain", "0.8,0.8", "--decision-url", new Uri(_models.DecisionUrl, "/missing").ToString()),
            new StringWriter(),
            stderr);

        Assert.Equal(0, exit);
        Assert.Contains("Model call failed:", stderr.ToString(), StringComparison.Ordinal);
        var thresholds = (await ReportAsync())["datasets"]![0]!["thresholds"]!.AsArray();
        Assert.Single(thresholds);
        Assert.All(thresholds[0]!["queries"]!.AsArray(), query => Assert.Contains("Note: unranked (decision model unavailable).", query!["notes"]!.AsArray().Select(note => note!.GetValue<string>())));
    }

    [Fact]
    public async Task A_longmemeval_question_that_cannot_be_written_faithfully_is_skipped_with_its_reason()
    {
        var path = Path.Combine(_root, "lme.json");
        await File.WriteAllTextAsync(path, """
            [
              {"question_id": "q1", "question_type": "t", "question": "Where?", "is_abstention": false, "answer_session_ids": ["gone"],
               "haystack_session_ids": ["s1"], "haystack_dates": ["2023/04/02 (Sun) 10:00"],
               "haystack_sessions": [[{"role": "user", "content": "Hello."}]]},
              {"question_id": "q2", "question_type": "t", "question": "When?", "is_abstention": false, "answer_session_ids": ["s/1"],
               "haystack_session_ids": ["s/1", "s_1"], "haystack_dates": ["2023/04/02 (Sun) 10:00", "2023/04/03 (Mon) 10:00"],
               "haystack_sessions": [[{"role": "user", "content": "A."}], [{"role": "user", "content": "B."}]]},
              {"question_id": "q3", "question_type": "t", "question": "Who?", "is_abstention": false, "answer_session_ids": ["s1"],
               "haystack_session_ids": ["s1"], "haystack_dates": ["someday"],
               "haystack_sessions": [[{"role": "user", "content": "C."}]]},
              {"question_id": "q4", "question_type": "t", "question": "What?", "is_abstention": false, "answer_session_ids": ["s1"],
               "haystack_session_ids": ["s1"], "haystack_dates": ["2023/04/02 (Sun) 10:00"],
               "haystack_sessions": [[{"role": "user", "content": "D."}]]}
            ]
            """);

        var (questions, skipped) = RegressionRunner.LongMemEvalQuestions(path);

        Assert.Equal(["q4"], questions.Select(question => question.Query.Id));
        Assert.Equal(["lme/user/2023-04/s1"], questions[0].Query.Targets);
        Assert.Equal(
            [
                "q1: the answer session gone is not in the haystack or has no text.",
                "q2: two haystack sessions have the same id (after replacing characters a file name cannot hold).",
                "q3: a haystack date is not yyyy/MM/dd.",
            ],
            skipped);
    }

    [Fact]
    public void Measure_scores_ranks_and_abstentions()
    {
        QueryOutcome[] outcomes =
        [
            new("a", "c", false, ["x", "y"], ["x", "z", "y"], []),
            new("b", "c", false, ["x"], ["z", "x"], []),
            new("c", "c", false, ["x"], [], []),
            new("d", "c", true, [], [], []),
            new("e", "c", true, [], ["z"], []),
        ];

        var metrics = RegressionRunner.Measure(outcomes);

        Assert.Equal(3, metrics.Positives);
        Assert.Equal(2, metrics.Negatives);
        Assert.Equal(2.0 / 3, metrics.RecallAt5, 6);
        Assert.Equal(1.0 / 3, metrics.HitAt1, 6);
        Assert.Equal(2.0 / 3, metrics.AllAt5, 6);
        Assert.Equal(0.5, metrics.Mrr, 6);
        Assert.Equal(1.0 / 3, metrics.FalseRejection, 6);
        Assert.Equal(0.5, metrics.Abstention, 6);
    }

    [Fact]
    public async Task Regression_forwards_config_query_prefix_and_cli_override_only_to_queries()
    {
        var corpus = Path.Combine(_root, "prefix-corpus");
        var sessionDir = Path.Combine(corpus, RegressionRunner.CodingRaw, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "cache-choice.jsonl"),
            """
            {"ts":"2026-10-05T10:00:00.000Z","role":"meta","title":"Cache Choice","cwd":"/repo/my-app"}
            {"ts":"2026-10-05T10:00:01.000Z","role":"user","text":"Use SQLite WAL mode."}
            """);
        await File.WriteAllTextAsync(
            Path.Combine(corpus, RegressionRunner.CodingRaw, "queries.yaml"),
            """
            queries:
              - id: q1
                category: lookup
                query: SQLite WAL
                scope: raw
                negative: false
                targets:
                  - raw: workstation/claude/2026-10/cache-choice
            """);

        var configPath = Path.Combine(_root, "config.yaml");
        await File.WriteAllTextAsync(configPath, $"""
            models:
              embedding:
                url: {_models.EmbeddingUrl}
                model: double-embedding
                queryPrefix: "Instruct: Retrieve passages\nQuery: "
              decision:
                url: {_models.DecisionUrl}
                model: double-decision
            """);

        var seen = new List<string>();
        var inner = _models.Embed;
        _models.Embed = text =>
        {
            lock (seen)
                seen.Add(text);
            return inner(text);
        };

        async Task<List<string>> RunWith(params string[] extra)
        {
            seen.Clear();
            var stderr = new StringWriter();
            string[] args =
            [
                "regress",
                "--from-config", configPath,
                "--datasets", RegressionRunner.CodingRaw,
                "--corpus", corpus,
                "--abstain", "0.85",
                "--no-cache",
                "--save", Path.Combine(_root, "prefix-report.json"),
                .. extra,
            ];
            Assert.Equal(0, await BenchmarkApp.RunAsync(args, new StringWriter(), stderr));
            Assert.Equal("", stderr.ToString());
            return [.. seen];
        }

        // 1. Config prefix applies to query only, never to indexed document text.
        var fromConfig = await RunWith();
        Assert.Contains("Instruct: Retrieve passages\nQuery: SQLite WAL", fromConfig);
        Assert.Contains(fromConfig, text => text.Contains("Use SQLite WAL mode.", StringComparison.Ordinal) && !text.Contains("Instruct:", StringComparison.Ordinal));

        // 2. Passing an empty --embedding-query-prefix clears the configured prefix.
        var cleared = await RunWith("--embedding-query-prefix", "");
        Assert.Contains("SQLite WAL", cleared);
        Assert.DoesNotContain(cleared, text => text.Contains("Instruct:", StringComparison.Ordinal));

        // 3. Explicit --embedding-query-prefix overrides the configured prefix.
        var overridden = await RunWith("--embedding-query-prefix", "query: ");
        Assert.Contains("query: SQLite WAL", overridden);
        Assert.DoesNotContain(overridden, text => text.Contains("Instruct:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Embedding_cache_isolates_endpoints_and_invalidates_dimension_mismatches()
    {
        var cacheDir = Path.Combine(_root, "embed-cache");
        var decision = ModelEndpoint.Generic(_models.DecisionUrl, "double-decision");

        // 1. Different endpoint URLs with the same model name and text must not share cache entries.
        using var secondServer = new ModelDouble();
        _models.Embed = _ => [1f, 0f, 0f, 0f];
        secondServer.Embed = _ => [0f, 1f, 0f, 0f];

        using (var clientA = new BenchmarkModelClient(
            ModelEndpoint.Generic(_models.EmbeddingUrl, "shared-model"),
            decision,
            cacheDir,
            noCache: false))
        {
            var vecA = await clientA.EmbedAsync(["same text"], CancellationToken.None);
            Assert.Equal([1f, 0f, 0f, 0f], vecA[0]);
            Assert.Equal(0, clientA.EmbeddingHits);
            Assert.Equal(1, clientA.EmbeddingMisses);
        }

        using (var clientB = new BenchmarkModelClient(
            ModelEndpoint.Generic(secondServer.EmbeddingUrl, "shared-model"),
            decision,
            cacheDir,
            noCache: false))
        {
            var vecB = await clientB.EmbedAsync(["same text"], CancellationToken.None);
            Assert.Equal([0f, 1f, 0f, 0f], vecB[0]);
            Assert.Equal(0, clientB.EmbeddingHits);
            Assert.Equal(1, clientB.EmbeddingMisses);
            Assert.Equal(1, secondServer.EmbeddingCalls);
        }

        // 2. Same endpoint URL switching from 4-dim to 8-dim must invalidate stale 4-dim cache entries
        //    and return all 8-dim vectors in a mixed hit+miss batch.
        _models.Embed = text => text == "same text"
            ? [1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f]
            : [8f, 7f, 6f, 5f, 4f, 3f, 2f, 1f];

        using (var clientUpgraded = new BenchmarkModelClient(
            ModelEndpoint.Generic(_models.EmbeddingUrl, "shared-model"),
            decision,
            cacheDir,
            noCache: false))
        {
            var mixed = await clientUpgraded.EmbedAsync(["same text", "new text"], CancellationToken.None);
            Assert.All(mixed, v => Assert.Equal(8, v.Length));
            Assert.Equal([1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f], mixed[0]);
            Assert.Equal([8f, 7f, 6f, 5f, 4f, 3f, 2f, 1f], mixed[1]);
        }

        // Subsequent call hits the refreshed 8-dim cache entry without calling the server again.
        var callsBefore = _models.EmbeddingCalls;
        using (var clientRefreshed = new BenchmarkModelClient(
            ModelEndpoint.Generic(_models.EmbeddingUrl, "shared-model"),
            decision,
            cacheDir,
            noCache: false))
        {
            var cached = await clientRefreshed.EmbedAsync(["same text"], CancellationToken.None);
            Assert.Equal(8, cached[0].Length);
            Assert.Equal(1, clientRefreshed.EmbeddingHits);
            Assert.Equal(0, clientRefreshed.EmbeddingMisses);
            Assert.Equal(callsBefore, _models.EmbeddingCalls);
        }
    }

    [Fact]
    public async Task Corpus_validation_rejects_duplicate_targets()
    {
        var codingRawDir = Path.Combine(_root, "dup-target-corpus");
        var sessionDir = Path.Combine(codingRawDir, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "dup-session.jsonl"),
            "{\"ts\":\"2026-10-05T10:00:00.000Z\",\"role\":\"user\",\"text\":\"Body text.\"}\n");
        await File.WriteAllTextAsync(
            Path.Combine(codingRawDir, "queries.yaml"),
            """
            queries:
              - id: dup-01
                category: lookup
                query: Body text
                scope: raw
                negative: false
                targets:
                  - raw: workstation/claude/2026-10/dup-session
                  - raw: workstation/claude/2026-10/dup-session
            """);

        var stderr = new StringWriter();
        var loaded = RegressionRunner.CodingRawCorpus(codingRawDir, stderr);

        Assert.Null(loaded);
        Assert.Contains("dup-01", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("duplicate", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(new[] { "regress", "--unknown-flag" }, "--unknown-flag")]
    [InlineData(new[] { "regress", "--from-config" }, "--from-config")]
    [InlineData(new[] { "regress", "extra-positional" }, "extra-positional")]
    [InlineData(new[] { "regress", "--no-cache", "unexpected" }, "unexpected")]
    public async Task Regress_rejects_unknown_flags_missing_values_and_positionals(string[] args, string expectedFragment)
    {
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(args, new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedFragment, stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void CodingRaw_corpus_passes_validation_and_meets_shape_constraints()
    {
        var codingRawDir = Path.Combine(BenchmarkPaths.BenchmarksRoot(), "corpus", RegressionRunner.CodingRaw);
        var stderr = new StringWriter();

        var loaded = RegressionRunner.CodingRawCorpus(codingRawDir, stderr);

        Assert.Equal("", stderr.ToString());
        Assert.NotNull(loaded);
        var (queries, findQueries) = loaded.Value;
        Assert.InRange(queries.Count, 25, 30);
        Assert.InRange(findQueries.Count, 12, 15);
        Assert.Contains(queries, q => q.Negative);
        Assert.Contains(queries, q => !q.Negative && q.TargetSpans is { Count: > 0 } spans && spans.All(s => s.HasLineRange));

        var transcripts = Directory.EnumerateFiles(Path.Combine(codingRawDir, "raw"), "*.jsonl", SearchOption.AllDirectories).ToList();
        Assert.InRange(transcripts.Count, 10, 12);
        foreach (var file in transcripts)
        {
            var lines = File.ReadAllLines(file);
            Assert.InRange(lines.Length, 100, 260);
        }
    }

    [Fact]
    public async Task CodingRaw_regression_reports_session_chunk_pool_and_raw_find_metrics()
    {
        var codingRawDir = Path.Combine(BenchmarkPaths.BenchmarksRoot(), "corpus", RegressionRunner.CodingRaw);
        var (queries, findQueries) = RegressionRunner.CodingRawCorpus(codingRawDir, Console.Error)!.Value;
        // Pick the option matching the target session's title so the oracle exercises session and chunk scoring.
        var titles = Directory.EnumerateFiles(Path.Combine(codingRawDir, "raw"), "*.jsonl", SearchOption.AllDirectories)
            .ToDictionary(
                path => Path.GetRelativePath(Path.Combine(codingRawDir, "raw"), path).Replace('\\', '/')[..^".jsonl".Length],
                path => JsonDocument.Parse(File.ReadLines(path).First()).RootElement.GetProperty("title").GetString()!,
                StringComparer.Ordinal);
        Oracle(queries.ToDictionary(query => query.Query, query => query.Targets), rawMarkers: titles);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await BenchmarkApp.RunAsync(Args("--datasets", RegressionRunner.CodingRaw, "--abstain", "0.85"), stdout, stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exit);

        var text = stdout.ToString();
        Assert.Contains("=== coding-raw ===", text, StringComparison.Ordinal);
        Assert.Contains("Pool@16=", text, StringComparison.Ordinal);
        Assert.Contains("Pool@20=", text, StringComparison.Ordinal);
        Assert.Contains("Pool@24=", text, StringComparison.Ordinal);
        Assert.Contains("Pool@30=", text, StringComparison.Ordinal);
        Assert.Contains("ChunkRecall@5", text, StringComparison.Ordinal);
        Assert.Contains("ChunkHit@1", text, StringComparison.Ordinal);
        Assert.Contains("Raw find lexical", text, StringComparison.Ordinal);

        var report = await ReportAsync();
        var dataset = report["datasets"]![0]!;
        Assert.Equal(RegressionRunner.CodingRaw, dataset["dataset"]!.GetValue<string>());

        var overall = dataset["thresholds"]![0]!["overall"]!;
        Assert.Equal(queries.Count(q => !q.Negative), overall["positives"]!.GetValue<int>());
        Assert.Equal(queries.Count(q => q.Negative), overall["negatives"]!.GetValue<int>());
        Assert.NotNull(overall["recallAt5"]);
        Assert.NotNull(overall["hitAt1"]);
        Assert.NotNull(overall["allAt5"]);
        Assert.NotNull(overall["mrr"]);
        Assert.NotNull(overall["falseRejection"]);
        Assert.NotNull(overall["abstention"]);
        Assert.True(overall["chunkPositives"]!.GetValue<int>() > 0);
        Assert.NotNull(overall["chunkRecallAt5"]);
        Assert.NotNull(overall["chunkHitAt1"]);
        Assert.InRange(overall["poolAt16"]!.GetValue<double>(), 0.0, 1.0);
        Assert.InRange(overall["poolAt20"]!.GetValue<double>(), 0.0, 1.0);
        Assert.InRange(overall["poolAt24"]!.GetValue<double>(), 0.0, 1.0);
        Assert.InRange(overall["poolAt30"]!.GetValue<double>(), 0.0, 1.0);
        Assert.True(overall["poolAt30"]!.GetValue<double>() >= overall["poolAt16"]!.GetValue<double>());

        var rawFind = dataset["rawFind"]!["overall"]!;
        Assert.Equal(findQueries.Count(q => !q.Negative), rawFind["positives"]!.GetValue<int>());
        Assert.Equal(findQueries.Count(q => q.Negative), rawFind["negatives"]!.GetValue<int>());
        Assert.True(rawFind["hitRate"]!.GetValue<double>() > 0.7, text);
        Assert.True(rawFind["chunkHitRate"]!.GetValue<double>() > 0.5, text);
        Assert.Equal(1.0, rawFind["abstention"]!.GetValue<double>());
    }

    [Fact]
    public void Measure_decouples_session_hit_from_chunk_line_range_overlap_and_scores_pool_cutoffs()
    {
        var session = "workstation/claude/2026-10/s01";
        var pool = Enumerable.Range(1, 30).Select(i => i == 18 ? session : $"other/s{i:D2}").ToList();

        // Same session returned at rank 1, but wrong chunk line range [1, 20] vs target #L100-115.
        QueryOutcome[] wrongChunk =
        [
            new(
                "q-wrong-chunk",
                "drift",
                false,
                [session],
                [session],
                [],
                [new TargetSpan(session, 100, 115)],
                [new ReturnedHit(session, 1, 20)],
                pool),
        ];

        var wrongMetrics = RegressionRunner.Measure(wrongChunk);
        Assert.Equal(1.0, wrongMetrics.HitAt1, 6);
        Assert.Equal(1.0, wrongMetrics.RecallAt5, 6);
        Assert.Equal(1, wrongMetrics.ChunkPositives);
        Assert.Equal(0.0, wrongMetrics.ChunkHitAt1!.Value, 6);
        Assert.Equal(0.0, wrongMetrics.ChunkRecallAt5!.Value, 6);
        Assert.Equal(0.0, wrongMetrics.PoolAt16!.Value, 6);
        Assert.Equal(1.0, wrongMetrics.PoolAt20!.Value, 6);
        Assert.Equal(1.0, wrongMetrics.PoolAt24!.Value, 6);
        Assert.Equal(1.0, wrongMetrics.PoolAt30!.Value, 6);

        // Same session returned at rank 1 with overlapping chunk [95, 105] vs target #L100-115.
        QueryOutcome[] overlappingChunk =
        [
            new(
                "q-right-chunk",
                "drift",
                false,
                [session],
                [session],
                [],
                [new TargetSpan(session, 100, 115)],
                [new ReturnedHit(session, 95, 105)],
                pool),
        ];

        var rightMetrics = RegressionRunner.Measure(overlappingChunk);
        Assert.Equal(1.0, rightMetrics.HitAt1, 6);
        Assert.Equal(1.0, rightMetrics.ChunkHitAt1!.Value, 6);
        Assert.Equal(1.0, rightMetrics.ChunkRecallAt5!.Value, 6);
    }

    [Fact]
    public async Task CodingRaw_validation_rejects_out_of_bounds_line_range_and_malformed_jsonl()
    {
        var dir = Path.Combine(_root, "bad-coding-raw");
        var sessionDir = Path.Combine(dir, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "bad.jsonl"),
            "{\"ts\":\"2026-10-01T10:00:00.000Z\",\"role\":\"user\",\"text\":\"hello\"}\n"
            + "{\"ts\":\"2026-10-01T10:00:05.000Z\",\"role\":\"unknown\",\"text\":\"nope\"}\n");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "queries.yaml"),
            """
            queries:
              - id: q1
                category: test
                query: hello
                scope: raw
                negative: false
                targets:
                  - raw: workstation/claude/2026-10/bad#L1-50
              - id: q2
                category: test
                query: hello
                scope: raw
                negative: false
                targets:
                  - raw: workstation/claude/2026-10/bad#L5-2
            """);

        var stderr = new StringWriter();
        var loaded = RegressionRunner.CodingRawCorpus(dir, stderr);

        Assert.Null(loaded);
        var text = stderr.ToString();
        Assert.Contains("role 'unknown'", text, StringComparison.Ordinal);
        Assert.Contains("exceeds file length", text, StringComparison.Ordinal);
        Assert.Contains("invalid line range", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CodingRaw_runs_find_queries_even_when_semantic_queries_are_empty()
    {
        var corpusRoot = Path.Combine(_root, "find-only-corpus");
        var sessionDir = Path.Combine(corpusRoot, RegressionRunner.CodingRaw, "raw", "workstation", "claude", "2026-10");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(
            Path.Combine(sessionDir, "s1.jsonl"),
            "{\"ts\":\"2026-10-01T10:00:00.000Z\",\"role\":\"user\",\"text\":\"ExactSymbolToken_99 failed to bind.\"}\n");
        await File.WriteAllTextAsync(
            Path.Combine(corpusRoot, RegressionRunner.CodingRaw, "queries.yaml"),
            """
            queries: []
            find_queries:
              - id: f1
                category: literal
                query: ExactSymbolToken_99
                limit: 5
                targets:
                  - raw: workstation/claude/2026-10/s1#L1-1
            """);

        var stderr = new StringWriter();
        var exit = await BenchmarkApp.RunAsync(Args("--datasets", RegressionRunner.CodingRaw, "--corpus", corpusRoot), new StringWriter(), stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exit);
        var rawFind = (await ReportAsync())["datasets"]![0]!["rawFind"]!;
        Assert.NotNull(rawFind);
        Assert.Equal(1, rawFind["overall"]!["positives"]!.GetValue<int>());
        Assert.Equal(1.0, rawFind["overall"]!["hitRate"]!.GetValue<double>());
    }
}
