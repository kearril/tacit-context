using System.Globalization;
using TacitContext.Core;
using TacitContext.Core.Settings;

namespace TacitContext.Benchmarks;

public static class Program
{
    public static Task<int> Main(string[] args) =>
        BenchmarkApp.RunAsync(args, Console.Out, Console.Error);
}

/// <summary>In-process entry point for the benchmark CLI, shared by <see cref="Program"/> and tests.</summary>
public static class BenchmarkApp
{
    public static async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help")
        {
            PrintUsage(output);
            return 0;
        }

        var command = args[0];
        var options = ParseFlags(args[1..]);
        return command switch
        {
            "perf" => await RunPerfAsync(options, output, error, cancellationToken),
            "regress" => await RunRegressionAsync(options, output, error, cancellationToken),
            _ => Fail(error, $"Unknown command: {command}"),
        };
    }

    private static async Task<int> RunPerfAsync(
        Dictionary<string, string?> flags,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var scalesText = flags.GetValueOrDefault("--scales") ?? "500,2000,10000";
        var scales = new List<int>();
        foreach (var part in scalesText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                return Fail(error, $"Invalid scale value: {part}");
            scales.Add(parsed);
        }

        var iterations = ParseInt(flags.GetValueOrDefault("--iterations")) ?? 30;
        var warmup = ParseInt(flags.GetValueOrDefault("--warmup")) ?? 5;
        var dimension = ParseInt(flags.GetValueOrDefault("--dimension")) ?? 1024;
        var savePath = flags.GetValueOrDefault("--save");

        var runOptions = new PerfRunOptions(scales, iterations, warmup, dimension, savePath);
        return await PerfRunner.RunAsync(runOptions, output, error, cancellationToken);
    }

    private static async Task<int> RunRegressionAsync(
        Dictionary<string, string?> flags,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var cacheDir = flags.GetValueOrDefault("--cache-dir") ?? BenchmarkPaths.DefaultCacheDir();
        var thresholds = new List<double>();
        foreach (var part in (flags.GetValueOrDefault("--abstain") ?? "0.8,0.85").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold) || threshold is <= 0 or > 1)
                return Fail(error, $"Invalid abstain threshold: {part}");
            if (!thresholds.Contains(threshold))
                thresholds.Add(threshold);
        }
        if (thresholds.Count == 0)
            return Fail(error, "Give at least one abstain threshold.");

        ModelEndpoint? embedding = null;
        ModelEndpoint? decision = null;
        if (flags.GetValueOrDefault("--from-config") is { Length: > 0 } fromConfig)
        {
            var loaded = TryLoadModelsFromConfig(fromConfig, error);
            if (loaded is null)
                return 1;
            (embedding, decision) = loaded.Value;
        }

        embedding = ApplyExplicitOverrides(embedding, flags, "embedding");
        decision = ApplyExplicitOverrides(decision, flags, "decision");
        if (embedding is null || decision is null)
            return Fail(error, "regress needs the embedding and decision endpoints (--from-config and/or explicit flags).");

        var runOptions = new RegressionOptions(
            CorpusDir: flags.GetValueOrDefault("--corpus") ?? BenchmarkPaths.DefaultCorpusDir(),
            DatasetsDir: flags.GetValueOrDefault("--datasets-dir") ?? Path.Combine(cacheDir, "datasets"),
            LongMemEvalFile: flags.GetValueOrDefault("--longmemeval-file") ?? RegressionRunner.DefaultLongMemEvalFile,
            Embedding: embedding,
            Decision: decision,
            CacheDir: cacheDir,
            NoCache: flags.ContainsKey("--no-cache"),
            AbstainThresholds: thresholds,
            Datasets: (flags.GetValueOrDefault("--datasets") ?? $"{RegressionRunner.Own},{RegressionRunner.LongMemEval},{RegressionRunner.Locomo}")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            SavePath: flags.GetValueOrDefault("--save"),
            BaselinePath: flags.GetValueOrDefault("--baseline"));
        return await RegressionRunner.RunAsync(runOptions, output, error, cancellationToken);
    }

    /// <summary>
    /// Reads only the model endpoints from an existing <c>config.yaml</c> without modifying the
    /// source directory or opening the context repository configured in it.
    /// </summary>
    private static (ModelEndpoint Embedding, ModelEndpoint Decision)? TryLoadModelsFromConfig(string path, TextWriter error)
    {
        var expanded = ExpandHome(path);
        var configFile = Directory.Exists(expanded) ? Path.Combine(expanded, "config.yaml") : expanded;
        if (!File.Exists(configFile))
        {
            error.WriteLine($"Config file not found: {configFile}");
            return null;
        }

        try
        {
            // The models only: the context and raw paths the config names are never opened.
            var options = TacitOptions.FromEnvironment() with { TacitHome = Path.GetDirectoryName(Path.GetFullPath(configFile))! };
            var settings = SettingsLoader.Read(options, configFile, File.ReadAllText(configFile));
            if (settings.Embedding is not { } embedding || settings.Decision is not { } decision)
            {
                error.WriteLine($"{configFile} must configure both models.embedding and models.decision.");
                return null;
            }
            return (ToEndpoint(embedding), ToEndpoint(decision));
        }
        catch (Exception ex) when (ex is TacitException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Failed to read models from {configFile}: {ex.Message}");
            return null;
        }
    }

    private static ModelEndpoint ToEndpoint(ModelConfig model) => new(model.Url, model.Model, model.ApiKey?.Value, model.Provider, model.QueryPrefix);

    private static string ExpandHome(string path)
    {
        if (path == "~")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
        return Path.GetFullPath(path);
    }

    private static ModelEndpoint? ApplyExplicitOverrides(ModelEndpoint? baseEndpoint, Dictionary<string, string?> flags, string role)
    {
        var urlText = flags.GetValueOrDefault($"--{role}-url");
        var model = flags.GetValueOrDefault($"--{role}-model");
        var apiKey = flags.GetValueOrDefault($"--{role}-key");
        var providerText = flags.GetValueOrDefault($"--{role}-provider");

        var url = !string.IsNullOrWhiteSpace(urlText) ? new Uri(urlText) : baseEndpoint?.Url;
        if (url is null)
            return null;

        var provider = !string.IsNullOrWhiteSpace(providerText)
            ? (string.Equals(providerText, "cloudflare", StringComparison.OrdinalIgnoreCase) ? ModelProvider.Cloudflare : ModelProvider.Generic)
            : baseEndpoint?.Provider ?? ModelProvider.Generic;

        var queryPrefix = role == "embedding"
            ? (flags.TryGetValue("--embedding-query-prefix", out var prefixFlag)
                ? SettingsLoader.NormalizeQueryPrefix(prefixFlag)
                : baseEndpoint?.QueryPrefix)
            : null;

        return new ModelEndpoint(
            url,
            !string.IsNullOrWhiteSpace(model) ? model : baseEndpoint?.Model ?? $"benchmark-{role}",
            !string.IsNullOrWhiteSpace(apiKey) ? apiKey : baseEndpoint?.ApiKey,
            provider,
            queryPrefix);
    }

    private static Dictionary<string, string?> ParseFlags(string[] args)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
                continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                result[arg] = args[i + 1];
                i++;
            }
            else
            {
                result[arg] = null;
            }
        }
        return result;
    }

    private static int? ParseInt(string? value) =>
        value is not null && int.TryParse(value, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;

    private static int Fail(TextWriter error, string message)
    {
        error.WriteLine(message);
        return 1;
    }

    private static void PrintUsage(TextWriter output)
    {
        output.WriteLine("Usage: TacitContext.Benchmarks <perf|regress> [options]");
        output.WriteLine("  perf     Run scale and latency benchmarks across synthetic corpora");
        output.WriteLine("           --scales <500,2000,10000> --iterations <30> --warmup <5> --dimension <1024> --save <json>");
        output.WriteLine("  regress  Run the v2 search on the built-in corpus, LongMemEval-S and LoCoMo with real models and report recall and abstention");
        output.WriteLine("           --from-config <path> | --embedding-url <url> --embedding-model <name> [--embedding-query-prefix <text>] --decision-url <url> --decision-model <name>");
        output.WriteLine("           --datasets <own,longmemeval,locomo> --abstain <0.8,0.85> --corpus <dir> --datasets-dir <dir> --cache-dir <dir> --no-cache");
        output.WriteLine("           --longmemeval-file <name in the datasets dir, default longmemeval_s_cleaned.json>");
        output.WriteLine("           --baseline <json> --save <json>");
    }
}
