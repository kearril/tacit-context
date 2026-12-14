using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TacitContext.Core.Search;

namespace TacitContext.Benchmarks;

internal sealed record PerfRunOptions(
    IReadOnlyList<int> Scales,
    int Iterations,
    int Warmup,
    int Dimension,
    string? SavePath);

internal sealed record PerfBenchmarkReport(
    DateTimeOffset GeneratedAt,
    int Dimension,
    int Iterations,
    int Warmup,
    IReadOnlyList<ScaleBenchmarkResult> Scales);

internal sealed record ScaleBenchmarkResult(
    int TargetChunks,
    int Pages,
    int Transcripts,
    int Chunks,
    double SyncColdMs,
    double SyncIncrementalMs,
    double FtsP50Ms,
    double FtsP95Ms,
    long FtsAllocBytes,
    double HybridP50Ms,
    double HybridP95Ms,
    long HybridAllocBytes,
    double EndToEndP50Ms,
    double EndToEndP95Ms,
    long EndToEndAllocBytes);

/// <summary>
/// Index and search latency of the v2 index over a synthetic corpus of pages and transcripts. The models are
/// in-process stand-ins that answer at once, so the numbers are the index's and the search pipeline's own.
/// </summary>
internal static class PerfRunner
{
    private const string StubEmbeddingModel = "perf-stub";

    private static readonly string[] Projects = ["my-app", "ops-infra", "data-pipeline", "desktop-tool"];

    private static readonly string[] Topics =
    [
        "数据库连接池耗尽", "边缘代理证书续期", "增量水位线回溯", "桌面热键冲突",
        "构建缓存失效", "容器网络超时", "分布式锁续约", "日志轮转磁盘打满",
        "查询计划退化", "索引重建阻塞", "异步队列重试", "配置热重载竞态",
    ];

    private static readonly string[] CodeTerms =
    [
        "pg_stat_statements", "WAL_CHECKPOINT_TRUNCATE", "SyncScheduler", "env.ps1",
        "ERR_CERT_AUTHORITY_INVALID", "max-old-space-size", "tokio::sync::RwLock", "frozen-lockfile",
        "ConnectionPoolTimeout", "BackoffPolicy", "ParquetPartitioner", "IndexPipeline",
    ];

    private static readonly string[] SampleQueries =
    [
        "数据库连接池耗尽 SyncScheduler",
        "边缘代理证书续期 ERR_CERT_AUTHORITY_INVALID",
        "增量水位线回溯 ParquetPartitioner",
        "桌面热键冲突 tokio::sync::RwLock",
        "构建缓存失效 env.ps1",
        "查询计划退化 pg_stat_statements",
        "索引重建阻塞 WAL_CHECKPOINT_TRUNCATE",
        "配置热重载竞态 BackoffPolicy",
    ];

    public static async Task<int> RunAsync(
        PerfRunOptions options,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (options.Scales.Count == 0 || options.Scales.Any(scale => scale <= 0))
        {
            error.WriteLine("Scales must contain positive integers.");
            return 1;
        }

        var results = new List<ScaleBenchmarkResult>(options.Scales.Count);
        foreach (var scale in options.Scales)
            results.Add(await RunScaleAsync(scale, options, cancellationToken));

        var report = new PerfBenchmarkReport(DateTimeOffset.UtcNow, options.Dimension, options.Iterations, options.Warmup, results);
        PrintReport(output, report);

        var savePath = options.SavePath ?? Path.Combine(BenchmarkPaths.DefaultResultsDir(), "perf-last.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(savePath))!);
        await File.WriteAllTextAsync(
            savePath,
            JsonSerializer.Serialize(report, BenchmarkStats.JsonOptions),
            new UTF8Encoding(false),
            cancellationToken);
        return 0;
    }

    private static async Task<ScaleBenchmarkResult> RunScaleAsync(int targetChunks, PerfRunOptions options, CancellationToken cancellationToken)
    {
        var root = Path.Combine(Path.GetTempPath(), "tacit-bench-perf-" + Guid.NewGuid().ToString("N")[..8]);
        var context = Path.Combine(root, "context");
        var raw = Path.Combine(root, "raw");
        try
        {
            var (pages, transcripts) = GenerateSyntheticCorpus(context, raw, targetChunks);
            var embedded = 0;
            Embed embed = (texts, _) =>
            {
                embedded += texts.Count;
                return Task.FromResult<float[][]?>(texts.Select(text => TextVector(text, options.Dimension)).ToArray());
            };
            // The decision model picks the first excerpt, so the end-to-end path returns hits rather than abstaining.
            Decide decide = (_, _, choices, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(
                choices.Keys.ToDictionary(key => key, key => key == "none" ? 0.05 : key == choices.Keys.First() ? 0.9 : 0.05 / choices.Count));
            var queryVectors = SampleQueries.Select(query => TextVector(query, options.Dimension)).ToArray();

            using var index = new SearchIndex(Path.Combine(root, "cache", "index.db"), context, raw, StubEmbeddingModel);
            var sw = Stopwatch.StartNew();
            index.SyncAll();
            var syncColdMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            index.SyncAll();
            var syncIncrementalMs = sw.Elapsed.TotalMilliseconds;

            await index.FillVectorsAsync((texts, ct) => embed(texts, ct), cancellationToken, batch: 512);
            var chunks = embedded;

            var fts = MeasureSync(options.Warmup, options.Iterations,
                i => index.Search(Layers.Page, SampleQueries[i % SampleQueries.Length], null));
            var hybrid = MeasureSync(options.Warmup, options.Iterations,
                i => index.Search(Layers.Page, SampleQueries[i % SampleQueries.Length], queryVectors[i % queryVectors.Length]));

            var search = new ContextSearch(index, embed, decide);
            var endToEnd = await MeasureAsync(options.Warmup, options.Iterations,
                i => search.SearchPagesAsync(SampleQueries[i % SampleQueries.Length], 5, cancellationToken));

            return new ScaleBenchmarkResult(
                TargetChunks: targetChunks,
                Pages: pages,
                Transcripts: transcripts,
                Chunks: chunks,
                SyncColdMs: syncColdMs,
                SyncIncrementalMs: syncIncrementalMs,
                FtsP50Ms: fts.P50,
                FtsP95Ms: fts.P95,
                FtsAllocBytes: fts.Alloc,
                HybridP50Ms: hybrid.P50,
                HybridP95Ms: hybrid.P95,
                HybridAllocBytes: hybrid.Alloc,
                EndToEndP50Ms: endToEnd.P50,
                EndToEndP95Ms: endToEnd.P95,
                EndToEndAllocBytes: endToEnd.Alloc);
        }
        finally
        {
            BenchmarkPaths.TryDeleteDirectory(root);
        }
    }

    private static (double P50, double P95, long Alloc) MeasureSync(int warmup, int iterations, Action<int> action)
    {
        for (var i = 0; i < warmup; i++)
            action(i);

        var times = new List<double>(iterations);
        var allocs = new List<long>(iterations);
        var sw = new Stopwatch();
        for (var i = 0; i < iterations; i++)
        {
            var beforeAlloc = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            action(i);
            sw.Stop();
            times.Add(sw.Elapsed.TotalMilliseconds);
            allocs.Add(Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - beforeAlloc));
        }

        return Summarize(times, allocs);
    }

    private static async Task<(double P50, double P95, long Alloc)> MeasureAsync(int warmup, int iterations, Func<int, Task> action)
    {
        for (var i = 0; i < warmup; i++)
            await action(i);

        var times = new List<double>(iterations);
        var allocs = new List<long>(iterations);
        var sw = new Stopwatch();
        for (var i = 0; i < iterations; i++)
        {
            // An awaited call may continue on another thread, so count the whole process.
            var beforeAlloc = GC.GetTotalAllocatedBytes(precise: false);
            sw.Restart();
            await action(i);
            sw.Stop();
            times.Add(sw.Elapsed.TotalMilliseconds);
            allocs.Add(Math.Max(0, GC.GetTotalAllocatedBytes(precise: false) - beforeAlloc));
        }

        return Summarize(times, allocs);
    }

    private static (double P50, double P95, long Alloc) Summarize(List<double> times, List<long> allocs)
    {
        times.Sort();
        allocs.Sort();
        return (BenchmarkStats.Percentile(times, 0.50), BenchmarkStats.Percentile(times, 0.95), allocs.Count == 0 ? 0 : allocs[allocs.Count / 2]);
    }

    /// <summary>
    /// Writes about half the target as short pages (one chunk each) and half as transcripts of six turns (two chunks
    /// each). The index decides the real chunk count, which the report gives.
    /// </summary>
    private static (int Pages, int Transcripts) GenerateSyntheticCorpus(string context, string raw, int targetChunks)
    {
        var utf8NoBom = new UTF8Encoding(false);
        var pagesDir = Path.Combine(context, "pages");
        Directory.CreateDirectory(pagesDir);
        var pageCount = Math.Max(1, targetChunks / 2);
        for (var i = 0; i < pageCount; i++)
        {
            var topic = Topics[i % Topics.Length];
            var code = CodeTerms[i % CodeTerms.Length];
            var day = new DateOnly(2026, 8, 1).AddDays(i % 90);
            var content = $$"""
                ---
                title: {{topic}}处理记录 #{{i}}
                summary: {{Projects[i % Projects.Length]}} 中 {{topic}} 与 {{code}} 参数调优总结
                updated: {{day:yyyy-MM-dd}}
                ---

                ## 背景
                在 {{Projects[i % Projects.Length]}} 运行期间观测到 {{topic}}，涉及组件 {{code}} 与批处理任务 #{{i}}。参见 [[item-{{(i + 1) % pageCount:D5}}]]。

                ## 排查过程
                通过核对慢查询与服务指标定位到 {{code}} 参数配置偏保守，调整并发上限并复测通过。

                ## 结论
                在 dev-box 与 workstation 统一落地新参数，并保留回滚检查清单（编号 {{i}}）。
                """;
            File.WriteAllText(Path.Combine(pagesDir, $"item-{i:D5}.md"), content.ReplaceLineEndings("\n") + "\n", utf8NoBom);
        }

        var month = Path.Combine(raw, "workstation", "claude", "2026-10");
        Directory.CreateDirectory(month);
        var transcriptCount = Math.Max(1, targetChunks / 4);
        for (var i = 0; i < transcriptCount; i++)
        {
            var topic = Topics[i % Topics.Length];
            var code = CodeTerms[i % CodeTerms.Length];
            var lines = new StringBuilder();
            for (var turn = 0; turn < 6; turn++)
            {
                var role = turn % 2 == 0 ? "user" : "assistant";
                var text = $"第 {i} 次会话第 {turn} 轮：讨论 {topic}，检查 {code} 的配置与日志，" + string.Concat(Enumerable.Repeat("记录现象和下一步。", 20));
                lines.Append(CultureInfo.InvariantCulture, $$"""{"ts":"2026-10-{{1 + i % 28:D2}}T09:00:{{turn:D2}}.000Z","role":"{{role}}","text":"{{text}}"}""").Append('\n');
            }
            File.WriteAllText(Path.Combine(month, $"s{i:D5}.jsonl"), lines.ToString(), utf8NoBom);
        }

        return (pageCount, transcriptCount);
    }

    /// <summary>A unit vector seeded by the text, so the same text always embeds the same way.</summary>
    private static float[] TextVector(string text, int dimension)
    {
        var seed = 0;
        foreach (var c in text)
            seed = unchecked(seed * 31 + c);
        var rng = new Random(seed);
        var vector = new float[dimension];
        double sumSq = 0;
        for (var i = 0; i < dimension; i++)
        {
            var value = (float)(rng.NextDouble() * 2.0 - 1.0);
            vector[i] = value;
            sumSq += (double)value * value;
        }
        var invNorm = (float)(1.0 / Math.Sqrt(sumSq));
        for (var i = 0; i < dimension; i++)
            vector[i] *= invNorm;
        return vector;
    }

    private static void PrintReport(TextWriter output, PerfBenchmarkReport report)
    {
        output.WriteLine($"=== Performance Benchmark (dim={report.Dimension}, warmup={report.Warmup}, iterations={report.Iterations}) ===");
        output.WriteLine($"{"Chunks",7} | {"SyncCold",9} | {"SyncInc",8} | {"FTS5 P50/P95",15} | {"FTS Alloc",10} | {"Hybrid P50/P95",16} | {"Hyb Alloc",10} | {"EndToEnd P50/P95",17} | {"E2E Alloc",10}");
        output.WriteLine(new string('-', 127));
        foreach (var s in report.Scales)
        {
            output.WriteLine(
                $"{s.Chunks,7} | {s.SyncColdMs,7:F1}ms | {s.SyncIncrementalMs,6:F1}ms | "
                + $"{s.FtsP50Ms,6:F2}/{s.FtsP95Ms,6:F2}ms | {FormatBytes(s.FtsAllocBytes),10} | "
                + $"{s.HybridP50Ms,6:F2}/{s.HybridP95Ms,6:F2}ms | {FormatBytes(s.HybridAllocBytes),10} | "
                + $"{s.EndToEndP50Ms,7:F2}/{s.EndToEndP95Ms,7:F2}ms | {FormatBytes(s.EndToEndAllocBytes),10}");
        }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F2} MB",
        >= 1024 => $"{bytes / 1024.0:F1} KB",
        _ => $"{bytes} B",
    };
}
