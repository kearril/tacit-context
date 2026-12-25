using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TacitContext.Core;
using TacitContext.Core.Documents;
using TacitContext.Core.Search;
using TacitContext.Core.Transcripts;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TacitContext.Benchmarks;

internal sealed record RegressionOptions(
    string CorpusDir,
    string DatasetsDir,
    string LongMemEvalFile,
    ModelEndpoint Embedding,
    ModelEndpoint Decision,
    string CacheDir,
    bool NoCache,
    IReadOnlyList<double> AbstainThresholds,
    IReadOnlySet<string> Datasets,
    string? SavePath,
    string? BaselinePath);

/// <summary>One expected target source with an optional 1-based inclusive line range (#Lfrom-to) for chunk-level scoring.</summary>
internal sealed record TargetSpan(string Source, int? LineFrom = null, int? LineTo = null)
{
    public bool HasLineRange => LineFrom is not null && LineTo is not null;

    public bool MatchesChunk(ReturnedHit hit) =>
        string.Equals(Source, hit.Source, StringComparison.Ordinal)
        && LineFrom is { } tFrom
        && LineTo is { } tTo
        && hit.LineFrom is { } hFrom
        && hit.LineTo is { } hTo
        && hFrom <= tTo
        && hTo >= tFrom;
}

internal sealed record ReturnedHit(string Source, int? LineFrom = null, int? LineTo = null);

/// <summary>One query of a dataset: what to search, which layer, and which sources answer it (none for a negative query).</summary>
internal sealed record RegressionQuery(
    string Id,
    string Category,
    string Query,
    string Layer,
    IReadOnlyList<string> Targets,
    IReadOnlyList<TargetSpan>? TargetSpans = null)
{
    public bool Negative => Targets.Count == 0;
}

/// <summary>One lexical <c>raw find</c> query evaluated without model calls.</summary>
internal sealed record RawFindQuery(
    string Id,
    string Category,
    string Query,
    int Limit,
    RawFindOptions Options,
    IReadOnlyList<string> Targets,
    IReadOnlyList<TargetSpan> TargetSpans)
{
    public bool Negative => Targets.Count == 0;
}

/// <summary>Where the targets of one query came in the answer, by source, best first; empty when the search abstained.</summary>
internal sealed record QueryOutcome(
    string Id,
    string Category,
    bool Negative,
    IReadOnlyList<string> Targets,
    IReadOnlyList<string> Returned,
    IReadOnlyList<string> Notes,
    IReadOnlyList<TargetSpan>? TargetSpans = null,
    IReadOnlyList<ReturnedHit>? ReturnedHits = null,
    IReadOnlyList<string>? Pool = null);

internal sealed record RegressionMetrics(
    int Positives,
    int Negatives,
    double RecallAt5,
    double HitAt1,
    double AllAt5,
    double Mrr,
    double FalseRejection,
    double Abstention,
    double? PoolAt16 = null,
    double? PoolAt20 = null,
    double? PoolAt24 = null,
    double? PoolAt30 = null,
    int? ChunkPositives = null,
    double? ChunkRecallAt5 = null,
    double? ChunkHitAt1 = null);

internal sealed record RawFindMetrics(
    int Positives,
    int Negatives,
    double HitRate,
    double HitAt1,
    int ChunkPositives,
    double? ChunkHitRate = null,
    double? ChunkHitAt1 = null,
    double? Abstention = null);

internal sealed record RawFindReport(
    RawFindMetrics Overall,
    IReadOnlyDictionary<string, RawFindMetrics> ByCategory,
    IReadOnlyList<QueryOutcome> Queries);

internal sealed record ThresholdReport(
    double Abstain,
    RegressionMetrics Overall,
    IReadOnlyDictionary<string, RegressionMetrics> ByCategory,
    IReadOnlyList<QueryOutcome> Queries);

internal sealed record DatasetReport(
    string Dataset,
    IReadOnlyList<ThresholdReport> Thresholds,
    RawFindReport? RawFind = null);

internal sealed record RegressionReport(DateTimeOffset GeneratedAt, string EmbeddingModel, string DecisionModel, IReadOnlyList<DatasetReport> Datasets);

/// <summary>
/// Recall and abstention of the v2 search (<see cref="ContextSearch"/>, the code the service runs) on the built-in corpus,
/// coding-raw, LongMemEval-S and LoCoMo, with the real models behind a response cache. Each abstain threshold reruns the same
/// searches; with the cache warm that costs no model calls, so a sweep is cheap.
/// </summary>
internal static partial class RegressionRunner
{
    public const string Own = "own";
    public const string CodingRaw = "coding-raw";
    public const string LongMemEval = "longmemeval";
    public const string Locomo = "locomo";
    public const string DefaultLongMemEvalFile = "longmemeval_s_cleaned.json";
    private const string LocomoFile = "locomo10.json";
    private const int TopK = 5;
    private const int PoolMaxK = 30;
    private static readonly TimeProvider UtcTime = new UtcTimeProvider();

    private sealed record DatasetRunSpec(
        string Name,
        IReadOnlyList<RegressionQuery> Queries,
        IReadOnlyList<RawFindQuery> FindQueries,
        Func<RegressionQuery, string> HaystackOf,
        Action<RegressionQuery, string> Fill);

    public static async Task<int> RunAsync(RegressionOptions options, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (options.Datasets.Except([Own, CodingRaw, LongMemEval, Locomo], StringComparer.OrdinalIgnoreCase).ToList() is [_, ..] unknown)
        {
            error.WriteLine($"Unknown dataset: {string.Join(", ", unknown)}. regress runs {Own}, {CodingRaw}, {LongMemEval} and {Locomo}.");
            return 1;
        }
        RegressionReport? baseline = null;
        if (options.BaselinePath is { } baselinePath)
        {
            try
            {
                baseline = JsonSerializer.Deserialize<RegressionReport>(File.ReadAllText(baselinePath), BenchmarkStats.JsonOptions);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                error.WriteLine($"The baseline {baselinePath} cannot be read as a regress report: {e.Message}");
                return 1;
            }
        }

        var runs = new List<DatasetRunSpec>();
        if (options.Datasets.Contains(Own))
        {
            if (Corpus(options.CorpusDir, error) is not { } queries)
                return 1;
            runs.Add(new DatasetRunSpec(Own, queries, [], _ => Own, (_, root) => CopyCorpus(options.CorpusDir, root)));
        }
        if (options.Datasets.Contains(CodingRaw))
        {
            var codingRawDir = Path.Combine(options.CorpusDir, CodingRaw);
            if (CodingRawCorpus(codingRawDir, error) is not { } loaded)
                return 1;
            runs.Add(new DatasetRunSpec(CodingRaw, loaded.Queries, loaded.FindQueries, _ => CodingRaw, (_, root) => CopyCorpus(codingRawDir, root)));
        }
        if (options.Datasets.Contains(LongMemEval))
        {
            var path = Path.Combine(options.DatasetsDir, options.LongMemEvalFile);
            if (!File.Exists(path))
            {
                error.WriteLine($"LongMemEval-S file not found: {path}");
                return 1;
            }
            var (questions, skipped) = LongMemEvalQuestions(path);
            foreach (var reason in skipped)
                error.WriteLine("Skipped " + reason);
            var byId = questions.ToDictionary(question => question.Query.Id, StringComparer.Ordinal);
            runs.Add(new DatasetRunSpec(
                LongMemEval,
                questions.Select(question => question.Query).ToList(),
                [],
                query => query.Id,
                (query, root) => WriteHaystack(byId[query.Id].Haystack, root)));
        }
        if (options.Datasets.Contains(Locomo))
        {
            var path = Path.Combine(options.DatasetsDir, LocomoFile);
            if (!File.Exists(path))
            {
                error.WriteLine($"LoCoMo file not found: {path}");
                return 1;
            }
            var (conversations, skipped) = LocomoQuestions(path);
            foreach (var reason in skipped)
                error.WriteLine("Skipped " + reason);
            var conversationOf = conversations
                .SelectMany(conversation => conversation.Queries.Select(query => (query.Id, conversation)))
                .ToDictionary(pair => pair.Id, pair => pair.conversation, StringComparer.Ordinal);
            runs.Add(new DatasetRunSpec(
                Locomo,
                conversations.SelectMany(conversation => conversation.Queries).ToList(),
                [],
                query => conversationOf[query.Id].Id,
                (query, root) => WriteHaystack(conversationOf[query.Id].Haystack, root)));
        }

        using var models = new BenchmarkModelClient(options.Embedding, options.Decision, options.CacheDir, options.NoCache);
        // Like the service's adapters, a failed call answers null and the search notes that it ran without the model.
        Embed embed = async (texts, ct) => await Answered(() => models.EmbedAsync(texts, ct));
        Decide decide = async (state, instructions, choices, ct) => await Answered(() => models.ChooseAsync(state, instructions, choices, ct));
        async Task<T?> Answered<T>(Func<Task<T>> call) where T : class
        {
            try
            {
                return await call();
            }
            catch (InvalidOperationException e)
            {
                error.WriteLine("Model call failed: " + e.Message);
                return null;
            }
        }

        var datasets = new List<DatasetReport>();
        foreach (var run in runs)
        {
            var findSuffix = run.FindQueries.Count > 0 ? $" + {run.FindQueries.Count} raw-find queries" : "";
            output.WriteLine($"=== {run.Name}: {run.Queries.Count} queries{findSuffix} over {run.Queries.Select(run.HaystackOf).Distinct().Count()} haystacks ===");
            datasets.Add(await RunDatasetAsync(run, options, embed, decide, output, cancellationToken));
        }

        var report = new RegressionReport(DateTimeOffset.UtcNow, options.Embedding.Model, options.Decision.Model, datasets);
        foreach (var dataset in datasets)
            Print(output, dataset, baseline?.Datasets.FirstOrDefault(old => old.Dataset == dataset.Dataset)?.Thresholds.ToDictionary(old => old.Abstain, old => old.Overall));
        output.WriteLine($"Model cache: embedding hit={models.EmbeddingHits} miss={models.EmbeddingMisses}; decision hit={models.DecisionHits} miss={models.DecisionMisses}");
        if (models.DecisionMisses > 0)
            output.WriteLine($"Decision calls made: average {models.DecisionMilliseconds / models.DecisionMisses:F0} ms (spec stop condition: above 2500 ms on average).");

        var savePath = options.SavePath ?? Path.Combine(BenchmarkPaths.DefaultResultsDir(), "regress-last.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(savePath))!);
        await File.WriteAllTextAsync(savePath, JsonSerializer.Serialize(report, BenchmarkStats.JsonOptions), new UTF8Encoding(false), cancellationToken);
        output.WriteLine($"Saved the report to {savePath}");
        return 0;
    }

    /// <summary>
    /// Searches every query once per threshold. <see cref="DatasetRunSpec.Fill"/> writes the corpus a query is searched in,
    /// and the index is built again whenever <see cref="DatasetRunSpec.HaystackOf"/> names another one: the built-in corpus
    /// serves every query, a LongMemEval haystack one question, a LoCoMo conversation all of its questions, which come in a row.
    /// </summary>
    private static async Task<DatasetReport> RunDatasetAsync(
        DatasetRunSpec run,
        RegressionOptions options,
        Embed embed,
        Decide decide,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var outcomes = options.AbstainThresholds.ToDictionary(threshold => threshold, _ => new List<QueryOutcome>());
        RawFindReport? rawFindReport = null;
        var root = Path.Combine(Path.GetTempPath(), "tacit-bench-regress-" + Guid.NewGuid().ToString("N")[..8]);
        SearchIndex? index = null;
        string? haystack = null;
        try
        {
            for (var i = 0; i < run.Queries.Count; i++)
            {
                var query = run.Queries[i];
                if (index is null || run.HaystackOf(query) != haystack)
                {
                    haystack = run.HaystackOf(query);
                    index?.Dispose();
                    index = null;
                    BenchmarkPaths.TryDeleteDirectory(root);
                    run.Fill(query, root);
                    index = new SearchIndex(Path.Combine(root, "cache", "index.db"), Path.Combine(root, "context"), Path.Combine(root, "raw"), options.Embedding.Model);
                    index.SyncAll();
                    await index.FillVectorsAsync((texts, ct) => embed(texts, ct), cancellationToken, batch: 128);
                }

                // Memoize this query's embedding across pool inspection and threshold sweeps so --no-cache makes one call per query.
                var queryInput = string.IsNullOrEmpty(options.Embedding.QueryPrefix)
                    ? query.Query
                    : options.Embedding.QueryPrefix + query.Query;
                float[][]? cachedQueryEmbed = null;
                var queryEmbedded = false;
                Embed queryEmbed = async (texts, ct) =>
                {
                    if (texts.Count == 1 && string.Equals(texts[0], queryInput, StringComparison.Ordinal))
                    {
                        if (!queryEmbedded)
                        {
                            cachedQueryEmbed = await embed(texts, ct);
                            queryEmbedded = true;
                        }
                        return cachedQueryEmbed;
                    }
                    return await embed(texts, ct);
                };

                List<string> poolSources;
                if (query.Layer == Layers.Raw && !index.HasRawSessions(new RawFilter()))
                {
                    poolSources = [];
                }
                else
                {
                    float[]? queryVector = null;
                    if (await queryEmbed([queryInput], cancellationToken) is [{ Length: > 0 } first]
                        && (index.Dimensions ?? first.Length) == first.Length)
                    {
                        queryVector = first;
                    }
                    var poolHits = query.Layer == Layers.Page
                        ? index.Search(Layers.Page, query.Query, queryVector, PoolMaxK)
                        : index.SearchRaw(query.Query, queryVector, new RawFilter(), PoolMaxK);
                    poolSources = poolHits.Select(hit => hit.Source).Distinct(StringComparer.Ordinal).Take(PoolMaxK).ToList();
                }

                foreach (var threshold in options.AbstainThresholds)
                {
                    var search = new ContextSearch(index, queryEmbed, decide, threshold, UtcTime, options.Embedding.QueryPrefix);
                    List<string> returned;
                    List<ReturnedHit> returnedHits;
                    IReadOnlyList<string> notes;
                    if (query.Layer == Layers.Page)
                    {
                        var answer = await search.SearchPagesAsync(query.Query, TopK, cancellationToken);
                        returnedHits = answer.Items.Select(item => new ReturnedHit(item.Slug, item.LineFrom, item.LineTo)).ToList();
                        returned = answer.Items.Select(item => item.Slug).Distinct(StringComparer.Ordinal).ToList();
                        notes = answer.Notes;
                    }
                    else
                    {
                        var answer = await search.SearchRawAsync(query.Query, TopK, cancellationToken);
                        returnedHits = answer.Items.Select(item => new ReturnedHit(item.Source, item.LineFrom, item.LineTo)).ToList();
                        returned = answer.Items.Select(item => item.Source).Distinct(StringComparer.Ordinal).ToList();
                        notes = answer.Notes;
                    }
                    outcomes[threshold].Add(new QueryOutcome(
                        query.Id,
                        query.Category,
                        query.Negative,
                        query.Targets,
                        returned,
                        notes,
                        query.TargetSpans,
                        returnedHits,
                        poolSources));
                }
                if ((i + 1) % 50 == 0 || i + 1 == run.Queries.Count)
                    output.WriteLine($"  searched {i + 1}/{run.Queries.Count}");
            }

            if (run.FindQueries.Count > 0 && index is not null)
                rawFindReport = RunRawFindQueries(index, run.FindQueries);
        }
        finally
        {
            index?.Dispose();
            BenchmarkPaths.TryDeleteDirectory(root);
        }

        return new DatasetReport(
            run.Name,
            options.AbstainThresholds
                .Select(threshold => new ThresholdReport(
                    threshold,
                    Measure(outcomes[threshold]),
                    outcomes[threshold].GroupBy(outcome => outcome.Category).OrderBy(group => group.Key, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => Measure(group.ToList())),
                    outcomes[threshold]))
                .ToList(),
            rawFindReport);
    }

    private static RawFindReport RunRawFindQueries(SearchIndex index, IReadOnlyList<RawFindQuery> findQueries)
    {
        Embed noEmbed = (_, _) => throw new InvalidOperationException("raw find must not call the embedding model.");
        Decide noDecide = (_, _, _, _) => throw new InvalidOperationException("raw find must not call the decision model.");
        var search = new ContextSearch(index, noEmbed, noDecide, time: UtcTime);

        var outcomes = new List<QueryOutcome>(findQueries.Count);
        foreach (var query in findQueries)
        {
            var answer = search.FindRaw(query.Query, query.Limit, query.Options);
            var returnedHits = answer.Items.Select(item => new ReturnedHit(item.Source, item.LineFrom, item.LineTo)).ToList();
            var returned = answer.Items.Select(item => item.Source).Distinct(StringComparer.Ordinal).ToList();
            outcomes.Add(new QueryOutcome(
                query.Id,
                query.Category,
                query.Negative,
                query.Targets,
                returned,
                answer.Notes,
                query.TargetSpans,
                returnedHits));
        }

        return new RawFindReport(
            MeasureRawFind(outcomes),
            outcomes.GroupBy(outcome => outcome.Category).OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => MeasureRawFind(group.ToList())),
            outcomes);
    }

    /// <summary>
    /// Recall@5 is the share of targets in the first five sources, averaged over positive queries; Hit@1 counts a target
    /// first; All@5 every target in the first five; MRR the first target's reciprocal rank. False rejection is a positive
    /// query answered with nothing, abstention a negative one answered with nothing. When targets carry line ranges
    /// (#Lfrom-to), ChunkRecall@5 and ChunkHit@1 score interval overlap independently of session-level metrics.
    /// </summary>
    internal static RegressionMetrics Measure(IReadOnlyList<QueryOutcome> outcomes)
    {
        var positives = outcomes.Where(outcome => !outcome.Negative).ToList();
        var negatives = outcomes.Where(outcome => outcome.Negative).ToList();
        double Mean(Func<QueryOutcome, double> score) => positives.Count == 0 ? 0 : positives.Average(score);
        static int Rank(QueryOutcome outcome) =>
            outcome.Returned.Select((source, i) => (source, i)).FirstOrDefault(hit => outcome.Targets.Contains(hit.source)) is { source: not null } first ? first.i + 1 : 0;

        var withPool = positives.Where(outcome => outcome.Pool is not null).ToList();
        double? PoolMean(int k) => withPool.Count == 0
            ? null
            : withPool.Average(outcome => (double)outcome.Targets.Count(target => outcome.Pool!.Take(k).Contains(target, StringComparer.Ordinal)) / outcome.Targets.Count);

        var ranged = positives
            .Where(outcome => outcome.TargetSpans is { Count: > 0 } spans && spans.Any(span => span.HasLineRange))
            .ToList();
        int? chunkPositives = ranged.Count > 0 ? ranged.Count : null;
        double? chunkRecallAt5 = null;
        double? chunkHitAt1 = null;
        if (ranged.Count > 0)
        {
            chunkRecallAt5 = ranged.Average(outcome =>
            {
                var targets = outcome.TargetSpans!.Where(span => span.HasLineRange).ToList();
                var topHits = (outcome.ReturnedHits ?? []).Take(TopK).ToList();
                return (double)targets.Count(target => topHits.Any(target.MatchesChunk)) / targets.Count;
            });
            chunkHitAt1 = ranged.Average(outcome =>
            {
                var targets = outcome.TargetSpans!.Where(span => span.HasLineRange).ToList();
                var firstHit = outcome.ReturnedHits is { Count: > 0 } hits ? hits[0] : null;
                return firstHit is not null && targets.Any(target => target.MatchesChunk(firstHit)) ? 1.0 : 0.0;
            });
        }

        return new RegressionMetrics(
            positives.Count,
            negatives.Count,
            Mean(outcome => (double)outcome.Targets.Count(outcome.Returned.Take(TopK).Contains) / outcome.Targets.Count),
            Mean(outcome => Rank(outcome) == 1 ? 1 : 0),
            Mean(outcome => outcome.Targets.All(outcome.Returned.Take(TopK).Contains) ? 1 : 0),
            Mean(outcome => Rank(outcome) is > 0 and var rank ? 1.0 / rank : 0),
            Mean(outcome => outcome.Returned.Count == 0 ? 1 : 0),
            negatives.Count == 0 ? 0 : negatives.Average(outcome => outcome.Returned.Count == 0 ? 1 : 0),
            PoolMean(16),
            PoolMean(20),
            PoolMean(24),
            PoolMean(30),
            chunkPositives,
            chunkRecallAt5,
            chunkHitAt1);
    }

    internal static RawFindMetrics MeasureRawFind(IReadOnlyList<QueryOutcome> outcomes)
    {
        var positives = outcomes.Where(outcome => !outcome.Negative).ToList();
        var negatives = outcomes.Where(outcome => outcome.Negative).ToList();
        var hitRate = positives.Count == 0
            ? 0
            : positives.Average(outcome => (double)outcome.Targets.Count(outcome.Returned.Contains) / outcome.Targets.Count);
        var hitAt1 = positives.Count == 0
            ? 0
            : positives.Average(outcome => outcome.Returned.Count > 0 && outcome.Targets.Contains(outcome.Returned[0]) ? 1.0 : 0.0);

        var ranged = positives
            .Where(outcome => outcome.TargetSpans is { Count: > 0 } spans && spans.Any(span => span.HasLineRange))
            .ToList();
        double? chunkHitRate = null;
        double? chunkHitAt1 = null;
        if (ranged.Count > 0)
        {
            chunkHitRate = ranged.Average(outcome =>
            {
                var targets = outcome.TargetSpans!.Where(span => span.HasLineRange).ToList();
                var hits = outcome.ReturnedHits ?? [];
                return (double)targets.Count(target => hits.Any(target.MatchesChunk)) / targets.Count;
            });
            chunkHitAt1 = ranged.Average(outcome =>
            {
                var targets = outcome.TargetSpans!.Where(span => span.HasLineRange).ToList();
                var firstHit = outcome.ReturnedHits is { Count: > 0 } hits ? hits[0] : null;
                return firstHit is not null && targets.Any(target => target.MatchesChunk(firstHit)) ? 1.0 : 0.0;
            });
        }

        double? abstention = negatives.Count == 0
            ? null
            : negatives.Average(outcome => outcome.Returned.Count == 0 ? 1.0 : 0.0);

        return new RawFindMetrics(positives.Count, negatives.Count, hitRate, hitAt1, ranged.Count, chunkHitRate, chunkHitAt1, abstention);
    }

    /// <summary>The corpus queries, or null with the reasons on <paramref name="error"/> when a page or query is not valid v2.</summary>
    internal static IReadOnlyList<RegressionQuery>? Corpus(string corpusDir, TextWriter error)
    {
        var problems = new List<string>();
        var pages = Directory.Exists(Path.Combine(corpusDir, "pages"))
            ? Directory.EnumerateFiles(Path.Combine(corpusDir, "pages"), "*.md").Order(StringComparer.Ordinal).ToList()
            : [];
        var pageLineCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            var text = File.ReadAllText(page);
            foreach (var problem in PageText.Parse(text).Problems)
                problems.Add($"{Path.GetFileName(page)}: {problem.Location}: {problem.Description}");
            pageLineCounts[Path.GetFileNameWithoutExtension(page)] = CountLines(text);
        }

        var rawLineCounts = LoadRawLineCounts(Path.Combine(corpusDir, "raw"), strictFourRole: false, problems);
        var queries = new List<RegressionQuery>();
        try
        {
            var root = LoadQueriesYamlRoot(Path.Combine(corpusDir, "queries.yaml"));
            if (!root.Children.TryGetValue(new YamlScalarNode("queries"), out var list) || list is not YamlSequenceNode items)
                throw new InvalidDataException("queries.yaml must be a mapping with a queries list.");
            foreach (var item in items)
            {
                if (item is not YamlMappingNode node)
                    throw new InvalidDataException($"queries.yaml line {item.Start.Line}: a query must be a mapping.");
                if (Query(node, pageLineCounts, rawLineCounts, problems, rawOnly: false) is { } query)
                    queries.Add(query);
            }
        }
        catch (Exception e) when (e is IOException or YamlException or InvalidDataException)
        {
            problems.Add(e.Message);
        }
        foreach (var id in queries.GroupBy(query => query.Id).Where(group => group.Count() > 1).Select(group => group.Key))
            problems.Add($"queries.yaml {id}: the id is used more than once.");

        if (problems.Count == 0)
            return queries;
        error.WriteLine("The corpus is not valid v2:");
        foreach (var problem in problems)
            error.WriteLine("  " + problem);
        return null;
    }

    /// <summary>
    /// Validates and loads the <c>coding-raw</c> corpus (4-role JSONL transcripts, semantic queries, and lexical
    /// <c>raw find</c> queries), or returns null with all reasons on <paramref name="error"/>.
    /// </summary>
    internal static (IReadOnlyList<RegressionQuery> Queries, IReadOnlyList<RawFindQuery> FindQueries)? CodingRawCorpus(string codingRawDir, TextWriter error)
    {
        var problems = new List<string>();
        var rawDir = Path.Combine(codingRawDir, "raw");
        if (!Directory.Exists(rawDir))
            problems.Add($"coding-raw directory missing raw/: {rawDir}");
        var rawLineCounts = LoadRawLineCounts(rawDir, strictFourRole: true, problems);
        if (rawLineCounts.Count == 0)
            problems.Add("coding-raw contains no valid raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl transcripts.");

        var emptyPages = new Dictionary<string, int>(StringComparer.Ordinal);
        var queries = new List<RegressionQuery>();
        var findQueries = new List<RawFindQuery>();
        try
        {
            var root = LoadQueriesYamlRoot(Path.Combine(codingRawDir, "queries.yaml"));
            if (!root.Children.TryGetValue(new YamlScalarNode("queries"), out var list) || list is not YamlSequenceNode items)
                throw new InvalidDataException("queries.yaml must be a mapping with a queries list.");
            foreach (var item in items)
            {
                if (item is not YamlMappingNode node)
                    throw new InvalidDataException($"queries.yaml line {item.Start.Line}: a query must be a mapping.");
                if (Query(node, emptyPages, rawLineCounts, problems, rawOnly: true) is { } query)
                    queries.Add(query);
            }

            if (root.Children.TryGetValue(new YamlScalarNode("find_queries"), out var findNode))
            {
                if (findNode is not YamlSequenceNode findItems)
                    throw new InvalidDataException("queries.yaml find_queries must be a list.");
                foreach (var item in findItems)
                {
                    if (item is not YamlMappingNode node)
                        throw new InvalidDataException($"queries.yaml line {item.Start.Line}: a find query must be a mapping.");
                    if (ParseFindQuery(node, rawLineCounts, problems) is { } findQuery)
                        findQueries.Add(findQuery);
                }
            }
        }
        catch (Exception e) when (e is IOException or YamlException or InvalidDataException)
        {
            problems.Add(e.Message);
        }

        var allIds = queries.Select(q => q.Id).Concat(findQueries.Select(q => q.Id));
        foreach (var id in allIds.GroupBy(id => id, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
            problems.Add($"queries.yaml {id}: the id is used more than once.");

        if (problems.Count == 0)
            return (queries, findQueries);
        error.WriteLine("The coding-raw corpus is not valid:");
        foreach (var problem in problems)
            error.WriteLine("  " + problem);
        return null;
    }

    private static YamlMappingNode LoadQueriesYamlRoot(string path)
    {
        var yaml = new YamlStream();
        using (var reader = new StreamReader(path))
            yaml.Load(reader);
        if (yaml.Documents is not [{ RootNode: YamlMappingNode root }])
            throw new InvalidDataException("queries.yaml must be a mapping.");
        return root;
    }

    private static Dictionary<string, int> LoadRawLineCounts(string rawDir, bool strictFourRole, List<string> problems)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!Directory.Exists(rawDir))
            return counts;

        // The index takes raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl only, so a transcript elsewhere is never found.
        foreach (var file in Directory.EnumerateFiles(rawDir, "*.jsonl", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(rawDir, file).Replace('\\', '/');
            var id = rel[..^".jsonl".Length];
            if (id.Count(c => c == '/') != 3)
            {
                if (strictFourRole)
                    problems.Add($"{rel}: transcript path must match <machine>/<client>/<YYYY-MM>/<session>.jsonl.");
                continue;
            }

            var text = File.ReadAllText(file);
            var lines = SplitLines(text);
            if (strictFourRole)
                ValidateTranscriptLines(rel, lines, problems);
            counts[id] = lines.Length;
        }
        return counts;
    }

    private static void ValidateTranscriptLines(string rel, string[] lines, List<string> problems)
    {
        var dialogueEntries = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var lineNo = i + 1;
            var rawLine = lines[i];
            if (rawLine.Length == 0)
            {
                problems.Add($"{rel}#L{lineNo}: blank lines are not allowed in normalized JSONL transcripts.");
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(rawLine);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    problems.Add($"{rel}#L{lineNo}: line must be a JSON object.");
                    continue;
                }

                var ts = root.TryGetProperty("ts", out var tsEl) && tsEl.ValueKind == JsonValueKind.String ? tsEl.GetString() : null;
                if (TranscriptCollector.NormalizeTimestamp(ts) is null)
                    problems.Add($"{rel}#L{lineNo}: missing or invalid ISO-8601 timestamp.");

                var role = root.TryGetProperty("role", out var roleEl) && roleEl.ValueKind == JsonValueKind.String ? roleEl.GetString() : null;
                switch (role)
                {
                    case "meta":
                        var hasTitle = root.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(titleEl.GetString());
                        var hasCwd = root.TryGetProperty("cwd", out var cwdEl) && cwdEl.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(cwdEl.GetString());
                        if (!hasTitle && !hasCwd)
                            problems.Add($"{rel}#L{lineNo}: meta entry must include title or cwd.");
                        break;
                    case "user":
                    case "assistant":
                        if (!root.TryGetProperty("text", out var textEl) || textEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(textEl.GetString()))
                            problems.Add($"{rel}#L{lineNo}: {role} entry must have non-empty text.");
                        else
                            dialogueEntries++;
                        break;
                    case "tool":
                        if (!root.TryGetProperty("summary", out var sumEl) || sumEl.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(sumEl.GetString()))
                            problems.Add($"{rel}#L{lineNo}: tool entry must have non-empty summary.");
                        else if (sumEl.GetString() is { } summary)
                        {
                            if (summary.Contains('\n') || summary.Contains('\r'))
                                problems.Add($"{rel}#L{lineNo}: tool summary must be single-line.");
                            if (summary.Length > TranscriptFiles.TitleLength)
                                problems.Add($"{rel}#L{lineNo}: tool summary exceeds {TranscriptFiles.TitleLength} chars ({summary.Length}).");
                        }
                        break;
                    default:
                        problems.Add($"{rel}#L{lineNo}: role '{role ?? "<missing>"}' is not one of meta/user/assistant/tool.");
                        break;
                }
            }
            catch (JsonException e)
            {
                problems.Add($"{rel}#L{lineNo}: invalid JSON ({e.Message}).");
            }
        }

        if (dialogueEntries == 0)
            problems.Add($"{rel}: transcript must contain at least one user or assistant entry.");
    }

    private static string[] SplitLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n");
        if (normalized.EndsWith('\n'))
            normalized = normalized[..^1];
        return normalized.Length == 0 ? [] : normalized.Split('\n');
    }

    private static int CountLines(string text) => SplitLines(text).Length;

    private static RegressionQuery? Query(
        YamlMappingNode node,
        Dictionary<string, int> pageLineCounts,
        Dictionary<string, int> rawLineCounts,
        List<string> problems,
        bool rawOnly)
    {
        var count = problems.Count;
        string? Scalar(string key) => node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? (value as YamlScalarNode)?.Value : null;
        var id = Scalar("id") ?? $"line {node.Start.Line}";
        void Problem(string text) => problems.Add($"queries.yaml {id}: {text}");

        var (targets, spans) = ParseTargets(node, pageLineCounts, rawLineCounts, Problem, rawOnly);
        if ((Scalar("negative") == "true") == targets.Count > 0)
            Problem("a negative query has no targets, a positive one has some.");
        if (Scalar("tag") is not null)
            Problem("tag filters were removed; remove tag from the query.");
        var layer = Scalar("scope") switch
        {
            "pages" when !rawOnly => Layers.Page,
            "pages" => InvalidRawOnlyScope(),
            "raw" => Layers.Raw,
            null => MissingScope(),
            var other => UnknownScope(other),
        };
        var query = new RegressionQuery(
            id,
            Scalar("category") ?? "uncategorized",
            Scalar("query") ?? "",
            layer,
            targets,
            spans.Any(span => span.HasLineRange) ? spans : null);
        if (ContextSearch.ValidateQuery(query.Query, TopK) is { } invalid)
            Problem(invalid);
        return problems.Count == count ? query : null;

        string MissingScope()
        {
            Problem("scope is required and must be pages or raw.");
            return Layers.Page;
        }

        string UnknownScope(string other)
        {
            Problem($"scope {other} is not pages or raw.");
            return Layers.Page;
        }

        string InvalidRawOnlyScope()
        {
            Problem("coding-raw queries must use scope: raw.");
            return Layers.Raw;
        }
    }

    private static RawFindQuery? ParseFindQuery(
        YamlMappingNode node,
        Dictionary<string, int> rawLineCounts,
        List<string> problems)
    {
        var count = problems.Count;
        string? Scalar(string key) => node.Children.TryGetValue(new YamlScalarNode(key), out var value) ? (value as YamlScalarNode)?.Value : null;
        var id = Scalar("id") ?? $"line {node.Start.Line}";
        void Problem(string text) => problems.Add($"queries.yaml {id}: {text}");

        var (targets, spans) = ParseTargets(node, [], rawLineCounts, Problem, rawOnly: true);
        if ((Scalar("negative") == "true") == targets.Count > 0)
            Problem("a negative query has no targets, a positive one has some.");

        var limit = ContextSearch.DefaultFindLimit;
        if (Scalar("limit") is { } limitText)
        {
            if (!int.TryParse(limitText, CultureInfo.InvariantCulture, out limit) || limit < 1)
                Problem($"invalid limit '{limitText}'.");
        }

        var any = false;
        if (Scalar("any") is { } anyText)
        {
            if (!bool.TryParse(anyText, out any))
                Problem($"invalid any flag '{anyText}'.");
        }

        var sort = Scalar("sort");
        if (!ContextSearch.TryParseFindSort(sort, out _, out var sortError))
            Problem(sortError!);

        var options = new RawFindOptions(
            Machine: Scalar("machine"),
            Client: Scalar("client"),
            Cwd: Scalar("cwd"),
            Since: Scalar("since"),
            Until: Scalar("until"),
            Any: any,
            Sort: sort);

        try
        {
            RawTimeRange.BuildFilter(options.Machine, options.Client, options.Cwd, options.Since, options.Until, UtcTime);
        }
        catch (TacitException e)
        {
            Problem(e.Message);
        }

        var queryText = Scalar("query") ?? "";
        if (ContextSearch.ValidateQuery(queryText, Math.Max(1, limit)) is { } invalid)
            Problem(invalid);

        return problems.Count == count
            ? new RawFindQuery(id, Scalar("category") ?? "uncategorized", queryText, limit, options, targets, spans)
            : null;
    }

    private static (List<string> Targets, List<TargetSpan> Spans) ParseTargets(
        YamlMappingNode node,
        Dictionary<string, int> pageLineCounts,
        Dictionary<string, int> rawLineCounts,
        Action<string> problem,
        bool rawOnly)
    {
        var targets = new List<string>();
        var spans = new List<TargetSpan>();
        var seenTargets = new HashSet<string>(StringComparer.Ordinal);
        if (node.Children.TryGetValue(new YamlScalarNode("targets"), out var list))
        {
            foreach (var target in (list as YamlSequenceNode)?.Children ?? [])
            {
                if (target is not YamlMappingNode { Children: [var (key, value)] }
                    || key is not YamlScalarNode { Value: "page" or "raw" } kind
                    || value is not YamlScalarNode { Value: { } rawName })
                {
                    problem("each target is one page: <slug> or raw: <id>.");
                    continue;
                }
                if (rawOnly && kind.Value != "raw")
                {
                    problem("coding-raw targets must use raw: <id>[#L<from>-<to>].");
                    continue;
                }

                var name = rawName;
                int? lineFrom = null;
                int? lineTo = null;
                var hashIdx = rawName.IndexOf('#');
                if (hashIdx >= 0)
                {
                    name = rawName[..hashIdx];
                    var fragment = rawName[hashIdx..];
                    var match = TargetLineRange().Match(fragment);
                    if (!match.Success
                        || !int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var parsedFrom)
                        || !int.TryParse(match.Groups[2].Value, CultureInfo.InvariantCulture, out var parsedTo)
                        || parsedFrom < 1
                        || parsedTo < parsedFrom)
                    {
                        problem($"target {kind.Value}: {rawName} has invalid line range (expected #L<from>-<to> with 1 <= from <= to).");
                        continue;
                    }
                    lineFrom = parsedFrom;
                    lineTo = parsedTo;
                }

                var lookup = kind.Value == "page" ? pageLineCounts : rawLineCounts;
                if (!lookup.TryGetValue(name, out var lineCount))
                {
                    problem($"target {kind.Value}: {name} is not in the corpus.");
                }
                else if (lineTo is { } to && to > lineCount)
                {
                    problem($"target {kind.Value}: {rawName} line range exceeds file length ({lineCount} lines).");
                }

                if (!seenTargets.Add($"{kind.Value}:{name}"))
                    problem($"duplicate target {kind.Value}: {name}.");

                targets.Add(name);
                spans.Add(new TargetSpan(name, lineFrom, lineTo));
            }
        }
        return (targets, spans);
    }

    private static void CopyCorpus(string corpusDir, string root)
    {
        Copy(Path.Combine(corpusDir, "pages"), Path.Combine(root, "context", "pages"));
        Copy(Path.Combine(corpusDir, "raw"), Path.Combine(root, "raw"));

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            if (!Directory.Exists(from))
                return;
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }

    /// <summary>Transcripts to search: raw/&lt;machine&gt;/&lt;client&gt;/&lt;YYYY-MM&gt;/&lt;session&gt;.jsonl, one per session.</summary>
    internal sealed record Haystack(string Machine, string Client, IReadOnlyList<(string Id, DateTimeOffset Timestamp, IReadOnlyList<(string Role, string Text)> Turns)> Sessions);

    internal sealed record LongMemEvalQuestion(RegressionQuery Query, Haystack Haystack);

    internal sealed record LocomoConversation(string Id, Haystack Haystack, IReadOnlyList<RegressionQuery> Queries);

    /// <summary>
    /// The LongMemEval-S questions with their haystacks as transcripts: each session becomes
    /// raw/lme/user/&lt;YYYY-MM&gt;/&lt;session&gt;.jsonl, and the answer sessions are the targets. Abstention questions
    /// are the negative ones. A question whose haystack cannot be written faithfully is skipped, with the reason.
    /// </summary>
    internal static (IReadOnlyList<LongMemEvalQuestion> Questions, IReadOnlyList<string> Skipped) LongMemEvalQuestions(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var questions = new List<LongMemEvalQuestion>();
        var skipped = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var questionId = item.GetProperty("question_id").GetString()!;
            // The cleaned Hugging Face release marks abstention questions with a "_abs" question_id suffix;
            // sampled subsets may also include an explicit boolean "is_abstention" field.
            var abstention = item.TryGetProperty("is_abstention", out var flag)
                ? flag.GetBoolean()
                : questionId.EndsWith("_abs", StringComparison.Ordinal);
            var ids = item.GetProperty("haystack_session_ids").EnumerateArray().Select(e => Safe(e.GetString()!)).ToList();
            var timestamps = item.GetProperty("haystack_dates").EnumerateArray().Select(e => ParseLongMemEvalDate(e.GetString()!)).ToList();
            var sessions = item.GetProperty("haystack_sessions").EnumerateArray()
                .Select((session, i) => (ids[i], timestamps[i] ?? default, (IReadOnlyList<(string, string)>)session.EnumerateArray()
                    .Select(turn => (turn.GetProperty("role").GetString() ?? "user", turn.GetProperty("content").GetString() ?? ""))
                    .Where(turn => turn.Item2.Trim().Length > 0)
                    .ToList()))
                .ToList();
            var answers = abstention ? [] : item.GetProperty("answer_session_ids").EnumerateArray().Select(e => Safe(e.GetString()!)).Distinct().ToList();

            string? reason =
                !seen.Add(questionId) ? "the question id is used more than once"
                : ids.Count != ids.Distinct().Count() ? "two haystack sessions have the same id (after replacing characters a file name cannot hold)"
                : timestamps.Contains(null) ? "a haystack date is not yyyy/MM/dd"
                : !abstention && answers.Count == 0 ? "a positive question names no answer session"
                : answers.FirstOrDefault(answer => sessions.All(session => session.Item1 != answer || session.Item3.Count == 0)) is { } lost
                    ? $"the answer session {lost} is not in the haystack or has no text"
                : null;
            if (reason is not null)
            {
                skipped.Add($"{questionId}: {reason}.");
                continue;
            }

            var monthOf = sessions.ToDictionary(session => session.Item1, session => session.Item2.ToString("yyyy-MM", CultureInfo.InvariantCulture), StringComparer.Ordinal);
            var query = new RegressionQuery(
                questionId,
                abstention ? "abstention" : item.GetProperty("question_type").GetString() ?? "unknown",
                item.GetProperty("question").GetString()!,
                Layers.Raw,
                answers.Select(id => $"lme/user/{monthOf[id]}/{id}").ToList());
            questions.Add(new LongMemEvalQuestion(query, new Haystack("lme", "user", sessions)));
        }
        return (questions, skipped);

    }

    /// <summary>The UTC timestamp of a LongMemEval date such as "2023/05/20 (Sat) 02:21", or null when it is not one.</summary>
    internal static DateTimeOffset? ParseLongMemEvalDate(string date)
    {
        if (date.Length < 10 || !DateOnly.TryParseExact(date[..10], "yyyy/MM/dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return null;
        var time = TimeOnly.MinValue;
        var lastSpace = date.LastIndexOf(' ');
        if (lastSpace > 10 && TimeOnly.TryParseExact(date[(lastSpace + 1)..], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime))
            time = parsedTime;
        return new DateTimeOffset(day, time, TimeSpan.Zero);
    }

    /// <summary>
    /// The LoCoMo conversations with their questions. Each conversation is one haystack, its sessions
    /// raw/locomo/&lt;conversation&gt;/&lt;YYYY-MM&gt;/s&lt;n&gt;.jsonl with each turn under its speaker's name, a shared photo
    /// as its caption; a question's targets are the sessions of its evidence (D&lt;session&gt;:&lt;turn&gt;). The
    /// categories are named as LoCoMo's paper numbers them. Adversarial questions ask about what one speaker said as
    /// if the other had: their evidence is still in the conversation, so they count as positives, in their own
    /// category, and LoCoMo has no negatives. A question without usable evidence is skipped, with the reason.
    /// </summary>
    internal static (IReadOnlyList<LocomoConversation> Conversations, IReadOnlyList<string> Skipped) LocomoQuestions(string path)
    {
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var conversations = new List<LocomoConversation>();
        var skipped = new List<string>();
        foreach (var sample in doc.RootElement.EnumerateArray())
        {
            var id = Safe(sample.GetProperty("sample_id").GetString()!);
            var conversation = sample.GetProperty("conversation");
            var sessions = new List<(string Id, DateTimeOffset Timestamp, IReadOnlyList<(string Role, string Text)> Turns)>();
            var monthOf = new Dictionary<int, string>();
            foreach (var property in conversation.EnumerateObject())
            {
                if (SessionKey().Match(property.Name) is not { Success: true } key || property.Value.ValueKind != JsonValueKind.Array)
                    continue;
                var number = int.Parse(key.Groups[1].Value, CultureInfo.InvariantCulture);
                var date = conversation.TryGetProperty($"{property.Name}_date_time", out var when) ? when.GetString() : null;
                if (ParseLocomoDate(date) is not { } timestamp)
                {
                    skipped.Add($"{id} session {number}: its date '{date}' is not a LoCoMo date; questions on it are skipped.");
                    continue;
                }
                var turns = property.Value.EnumerateArray()
                    .Select(turn => (turn.GetProperty("speaker").GetString() ?? "speaker", Said(turn)))
                    .Where(turn => turn.Item2.Length > 0)
                    .ToList();
                if (turns.Count == 0)
                    continue;
                monthOf[number] = timestamp.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                sessions.Add(($"s{number}", timestamp, turns));
            }

            var queries = new List<RegressionQuery>();
            var i = 0;
            foreach (var qa in sample.GetProperty("qa").EnumerateArray())
            {
                var questionId = $"{id}-q{++i}";
                var category = qa.TryGetProperty("category", out var c) && c.TryGetInt32(out var n) ? n : 0;
                var question = qa.TryGetProperty("question", out var q) ? q.GetString()?.Trim() ?? "" : "";
                var evidence = qa.TryGetProperty("evidence", out var e) && e.ValueKind == JsonValueKind.Array
                    ? e.EnumerateArray().Select(item => item.GetString() ?? "").ToList()
                    : [];
                var numbers = evidence.SelectMany(item => EvidenceSession().Matches(item).Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)))
                    .Distinct().ToList();
                string? reason =
                    question.Length == 0 ? "it has no question"
                    : numbers.Count == 0 ? $"its evidence ({string.Join(", ", evidence)}) names no session"
                    : numbers.FirstOrDefault(number => !monthOf.ContainsKey(number)) is var missing and > 0 ? $"its evidence names session {missing}, which has no text"
                    : null;
                if (reason is not null)
                {
                    skipped.Add($"{questionId}: {reason}.");
                    continue;
                }
                queries.Add(new RegressionQuery(questionId, LocomoCategory(category), question, Layers.Raw,
                    numbers.Order().Select(number => $"locomo/{id}/{monthOf[number]}/s{number}").ToList()));
            }
            conversations.Add(new LocomoConversation(id, new Haystack("locomo", id, sessions), queries));
        }
        return (conversations, skipped);

        static string Said(JsonElement turn)
        {
            var text = turn.TryGetProperty("text", out var t) ? t.GetString()?.Trim() ?? "" : "";
            var caption = turn.TryGetProperty("blip_caption", out var b) ? b.GetString()?.Trim() : null;
            return string.IsNullOrEmpty(caption) ? text : $"{text} [shares a photo: {caption}]".Trim();
        }
    }

    private static string LocomoCategory(int category) => category switch
    {
        1 => "multi-hop",
        2 => "temporal",
        3 => "open-domain",
        4 => "single-hop",
        5 => "adversarial",
        _ => "unknown",
    };

    /// <summary>The UTC timestamp of a LoCoMo date such as "1:56 pm on 8 May, 2023", or null when it is not one.</summary>
    internal static DateTimeOffset? ParseLocomoDate(string? date)
    {
        if (date is null || date.Split(" on ", 2) is not [var timePart, var dayPart]
            || !DateOnly.TryParseExact(dayPart.Trim(), ["d MMMM, yyyy", "d MMM, yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return null;
        var time = TimeOnly.TryParseExact(timePart.Trim(), ["h:mm tt", "hh:mm tt"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime)
            ? parsedTime
            : TimeOnly.MinValue;
        return new DateTimeOffset(day, time, TimeSpan.Zero);
    }

    [GeneratedRegex(@"^session_(\d+)$")]
    private static partial Regex SessionKey();

    [GeneratedRegex(@"D(\d+):\d+")]
    private static partial Regex EvidenceSession();

    [GeneratedRegex(@"^#L(\d+)-(\d+)$")]
    private static partial Regex TargetLineRange();

    private static string Safe(string id) => string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    private static void WriteHaystack(Haystack haystack, string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "context", "pages"));
        foreach (var (id, timestamp, turns) in haystack.Sessions.Where(session => session.Turns.Count > 0))
        {
            var month = timestamp.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var ts = timestamp.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var folder = Path.Combine(root, "raw", haystack.Machine, haystack.Client, month);
            Directory.CreateDirectory(folder);
            var lines = new StringBuilder();
            foreach (var (role, text) in turns)
                lines.Append(JsonSerializer.Serialize(new Dictionary<string, string> { ["ts"] = ts, ["role"] = role, ["text"] = text.Trim() })).Append('\n');
            File.WriteAllText(Path.Combine(folder, id + ".jsonl"), lines.ToString(), new UTF8Encoding(false));
        }
    }

    private sealed class UtcTimeProvider : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static void Print(TextWriter output, DatasetReport dataset, Dictionary<double, RegressionMetrics>? baseline)
    {
        output.WriteLine();
        output.WriteLine($"=== {dataset.Dataset} ===");
        output.WriteLine($"{"abstain",7} | {"Recall@5",14} | {"Hit@1",14} | {"All@5",14} | {"MRR",14} | {"FalseReject",14} | {"Abstention",14}");
        foreach (var threshold in dataset.Thresholds)
        {
            var now = threshold.Overall;
            var before = baseline?.GetValueOrDefault(threshold.Abstain);
            output.WriteLine(
                $"{threshold.Abstain,7:F2} | {Cell(now.RecallAt5, before?.RecallAt5)} | {Cell(now.HitAt1, before?.HitAt1)} | {Cell(now.AllAt5, before?.AllAt5)} | "
                + $"{Cell(now.Mrr, before?.Mrr)} | {Cell(now.FalseRejection, before?.FalseRejection)} | {Cell(now.Abstention, before?.Abstention)}");
        }

        var first = dataset.Thresholds[0];
        if (first.Overall.PoolAt16 is { } p16 && first.Overall.PoolAt20 is { } p20 && first.Overall.PoolAt24 is { } p24 && first.Overall.PoolAt30 is { } p30)
        {
            output.WriteLine($"Pre-decision pool (RRF): Pool@16={p16:P1}, Pool@20={p20:P1}, Pool@24={p24:P1}, Pool@30={p30:P1}");
        }

        if (dataset.Thresholds.Any(t => t.Overall.ChunkPositives is > 0))
        {
            output.WriteLine($"Chunk-level ({first.Overall.ChunkPositives} ranged positives):");
            output.WriteLine($"{"abstain",7} | {"ChunkRecall@5",14} | {"ChunkHit@1",14}");
            foreach (var threshold in dataset.Thresholds)
            {
                var now = threshold.Overall;
                var before = baseline?.GetValueOrDefault(threshold.Abstain);
                if (now.ChunkRecallAt5 is { } cr5 && now.ChunkHitAt1 is { } ch1)
                    output.WriteLine($"{threshold.Abstain,7:F2} | {Cell(cr5, before?.ChunkRecallAt5)} | {Cell(ch1, before?.ChunkHitAt1)}");
            }
        }

        output.WriteLine($"By category at abstain {first.Abstain:F2} (positives/negatives: Recall@5, MRR, abstention):");
        foreach (var (category, metrics) in first.ByCategory)
        {
            var chunkSuffix = metrics.ChunkRecallAt5 is { } cr5 && metrics.ChunkHitAt1 is { } ch1
                ? $"  ChunkR@5={cr5:P1} ChunkHit@1={ch1:P1}"
                : "";
            output.WriteLine($"  {category,-18} {metrics.Positives,3}/{metrics.Negatives,-3} {metrics.RecallAt5,7:P1} {metrics.Mrr,6:F3} {metrics.Abstention,7:P1}{chunkSuffix}");
        }
        var degraded = first.Queries.Count(query => query.Notes.Count > 0);
        if (degraded > 0)
            output.WriteLine($"  {degraded} searches ran degraded (a model did not answer); see the notes in the report.");

        if (dataset.RawFind is { } rawFind)
        {
            var o = rawFind.Overall;
            var chunkSummary = o.ChunkHitRate is { } chr && o.ChunkHitAt1 is { } cha1
                ? $", ChunkHitRate={chr:P1}, ChunkHit@1={cha1:P1}"
                : "";
            var negSummary = o.Abstention is { } abs ? $", Abstention={abs:P1}" : "";
            output.WriteLine($"Raw find lexical ({o.Positives} positives, {o.Negatives} negatives): HitRate={o.HitRate:P1}, Hit@1={o.HitAt1:P1}{chunkSummary}{negSummary}");
            foreach (var (category, metrics) in rawFind.ByCategory)
            {
                var catChunk = metrics.ChunkHitRate is { } cchr ? $" ChunkHit={cchr:P1}" : "";
                var catAbs = metrics.Abstention is { } cabs ? $" Abstention={cabs:P1}" : "";
                output.WriteLine($"  {category,-18} {metrics.Positives,3}/{metrics.Negatives,-3} HitRate={metrics.HitRate,6:P1} Hit@1={metrics.HitAt1,6:P1}{catChunk}{catAbs}");
            }
        }
    }

    private static string Cell(double value, double? before) =>
        before is { } old ? $"{value,6:P1} ({value - old:+0.0%;-0.0%;±0.0%})".PadLeft(14) : $"{value,14:P1}";
}
