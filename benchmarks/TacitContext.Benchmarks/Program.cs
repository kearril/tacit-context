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
    private static readonly HashSet<string> PerfValueFlags = new(StringComparer.Ordinal)
    {
        "--scales", "--iterations", "--warmup", "--dimension", "--save",
    };

    private static readonly HashSet<string> PerfBoolFlags = new(StringComparer.Ordinal);

    private static readonly HashSet<string> RegressValueFlags = new(StringComparer.Ordinal)
    {
        "--from-config",
        "--embedding-url", "--embedding-model", "--embedding-key", "--embedding-provider", "--embedding-query-prefix",
        "--decision-url", "--decision-model", "--decision-key", "--decision-provider",
        "--datasets", "--abstain", "--corpus", "--datasets-dir", "--longmemeval-file", "--cache-dir", "--save", "--baseline",
    };

    private static readonly HashSet<string> RegressBoolFlags = new(StringComparer.Ordinal)
    {
        "--no-cache",
    };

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
        return command switch
        {
            "perf" => await RunPerfAsync(args[1..], output, error, cancellationToken),
            "regress" => await RunRegressionAsync(args[1..], output, error, cancellationToken),
            _ => Fail(error, $"Unknown command: {command}"),
        };
    }

    private static async Task<int> RunPerfAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (!TryParseFlags(args, PerfValueFlags, PerfBoolFlags, error, out var flags, out var showHelp))
            return 1;
        if (showHelp)
        {
            PrintUsage(output);
            return 0;
        }

        var scalesText = flags.GetValueOrDefault("--scales") ?? "500,2000,10000";
        var scales = new List<int>();
        foreach (var part in scalesText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                return Fail(error, $"Invalid scale value: {part}");
            scales.Add(parsed);
        }
        if (scales.Count == 0)
            return Fail(error, "Invalid value for --scales: give at least one positive integer.");

        if (!TryParseIntOption(flags, "--iterations", defaultValue: 30, minValue: 1, error, out var iterations)
            || !TryParseIntOption(flags, "--warmup", defaultValue: 5, minValue: 0, error, out var warmup)
            || !TryParseIntOption(flags, "--dimension", defaultValue: 1024, minValue: 1, error, out var dimension))
            return 1;

        if (flags.TryGetValue("--save", out var savePath) && string.IsNullOrWhiteSpace(savePath))
            return Fail(error, "Invalid value for --save: path must not be empty.");

        var runOptions = new PerfRunOptions(scales, iterations, warmup, dimension, savePath);
        return await PerfRunner.RunAsync(runOptions, output, error, cancellationToken);
    }

    private static async Task<int> RunRegressionAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (!TryParseFlags(args, RegressValueFlags, RegressBoolFlags, error, out var flags, out var showHelp))
            return 1;
        if (showHelp)
        {
            PrintUsage(output);
            return 0;
        }

        foreach (var nonEmptyFlag in (string[])
            ["--from-config", "--embedding-url", "--embedding-model", "--embedding-provider",
             "--decision-url", "--decision-model", "--decision-provider",
             "--datasets", "--abstain", "--corpus", "--datasets-dir", "--longmemeval-file", "--cache-dir", "--save", "--baseline"])
        {
            if (flags.TryGetValue(nonEmptyFlag, out var raw) && string.IsNullOrWhiteSpace(raw))
                return Fail(error, $"Invalid value for {nonEmptyFlag}: value must not be empty.");
        }

        var cacheDir = flags.GetValueOrDefault("--cache-dir") ?? BenchmarkPaths.DefaultCacheDir();
        var thresholds = new List<double>();
        foreach (var part in (flags.GetValueOrDefault("--abstain") ?? "0.8,0.85").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var threshold)
                || double.IsNaN(threshold) || double.IsInfinity(threshold) || threshold is <= 0 or > 1)
                return Fail(error, $"Invalid abstain threshold: {part}");
            if (!thresholds.Contains(threshold))
                thresholds.Add(threshold);
        }
        if (thresholds.Count == 0)
            return Fail(error, "Give at least one abstain threshold.");

        var datasets = (flags.GetValueOrDefault("--datasets") ?? $"{RegressionRunner.Own},{RegressionRunner.LongMemEval},{RegressionRunner.Locomo}")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (datasets.Count == 0)
            return Fail(error, "Give at least one dataset.");

        ModelEndpoint? embedding = null;
        ModelEndpoint? decision = null;
        if (flags.GetValueOrDefault("--from-config") is { Length: > 0 } fromConfig)
        {
            var loaded = TryLoadModelsFromConfig(fromConfig, error);
            if (loaded is null)
                return 1;
            (embedding, decision) = loaded.Value;
        }

        if (!TryApplyExplicitOverrides(embedding, flags, "embedding", error, out embedding)
            || !TryApplyExplicitOverrides(decision, flags, "decision", error, out decision))
            return 1;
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
            Datasets: datasets,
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

    private static bool TryApplyExplicitOverrides(
        ModelEndpoint? baseEndpoint,
        Dictionary<string, string?> flags,
        string role,
        TextWriter error,
        out ModelEndpoint? endpoint)
    {
        endpoint = null;
        var urlFlag = $"--{role}-url";
        var providerFlag = $"--{role}-provider";
        var urlText = flags.GetValueOrDefault(urlFlag);
        var model = flags.GetValueOrDefault($"--{role}-model");
        var apiKey = flags.GetValueOrDefault($"--{role}-key");
        var providerText = flags.GetValueOrDefault(providerFlag);

        Uri? url = baseEndpoint?.Url;
        if (!string.IsNullOrWhiteSpace(urlText))
        {
            if (!Uri.TryCreate(urlText, UriKind.Absolute, out url))
            {
                error.WriteLine($"Invalid value for {urlFlag}: {urlText}");
                return false;
            }
        }

        ModelProvider provider = baseEndpoint?.Provider ?? ModelProvider.Generic;
        if (!string.IsNullOrWhiteSpace(providerText))
        {
            if (string.Equals(providerText, "cloudflare", StringComparison.OrdinalIgnoreCase))
                provider = ModelProvider.Cloudflare;
            else if (string.Equals(providerText, "generic", StringComparison.OrdinalIgnoreCase))
                provider = ModelProvider.Generic;
            else
            {
                error.WriteLine($"Invalid value for {providerFlag}: {providerText} (expected generic or cloudflare).");
                return false;
            }
        }

        if (url is null)
            return true;

        var queryPrefix = role == "embedding"
            ? (flags.TryGetValue("--embedding-query-prefix", out var prefixFlag)
                ? SettingsLoader.NormalizeQueryPrefix(prefixFlag)
                : baseEndpoint?.QueryPrefix)
            : null;

        endpoint = new ModelEndpoint(
            url,
            !string.IsNullOrWhiteSpace(model) ? model : baseEndpoint?.Model ?? $"benchmark-{role}",
            !string.IsNullOrWhiteSpace(apiKey) ? apiKey : baseEndpoint?.ApiKey,
            provider,
            queryPrefix);
        return true;
    }

    private static bool TryParseFlags(
        string[] args,
        HashSet<string> valueFlags,
        HashSet<string> boolFlags,
        TextWriter error,
        out Dictionary<string, string?> parsed,
        out bool showHelp)
    {
        parsed = new Dictionary<string, string?>(StringComparer.Ordinal);
        showHelp = false;
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "-h" or "--help")
            {
                showHelp = true;
                return true;
            }
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                error.WriteLine(arg.StartsWith("-", StringComparison.Ordinal)
                    ? $"Unknown option: {arg}"
                    : $"Unexpected positional argument: {arg}");
                return false;
            }

            var eq = arg.IndexOf('=');
            var name = eq >= 0 ? arg[..eq] : arg;
            var hasInlineValue = eq >= 0;
            var inlineValue = eq >= 0 ? arg[(eq + 1)..] : null;

            if (boolFlags.Contains(name))
            {
                if (hasInlineValue)
                {
                    error.WriteLine($"Option {name} does not take a value.");
                    return false;
                }
                parsed[name] = null;
                continue;
            }

            if (valueFlags.Contains(name))
            {
                if (hasInlineValue)
                {
                    parsed[name] = inlineValue;
                    continue;
                }
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error.WriteLine($"Missing value for option {name}.");
                    return false;
                }
                parsed[name] = args[++i];
                continue;
            }

            error.WriteLine($"Unknown option: {name}");
            return false;
        }
        return true;
    }

    private static bool TryParseIntOption(
        Dictionary<string, string?> flags,
        string flag,
        int defaultValue,
        int minValue,
        TextWriter error,
        out int value)
    {
        value = defaultValue;
        if (!flags.TryGetValue(flag, out var raw))
            return true;
        if (!int.TryParse(raw, CultureInfo.InvariantCulture, out var parsed) || parsed < minValue)
        {
            error.WriteLine($"Invalid value for {flag}: {raw} (must be an integer >= {minValue}).");
            return false;
        }
        value = parsed;
        return true;
    }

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
        output.WriteLine("  regress  Run the v2 search on the built-in corpus, coding-raw, LongMemEval-S and LoCoMo with real models and report recall and abstention");
        output.WriteLine("           --from-config <path> | --embedding-url <url> --embedding-model <name> [--embedding-query-prefix <text>] --decision-url <url> --decision-model <name>");
        output.WriteLine("           --datasets <own,longmemeval,locomo[,coding-raw]> --abstain <0.8,0.85> --corpus <dir> --datasets-dir <dir> --cache-dir <dir> --no-cache");
        output.WriteLine("           --longmemeval-file <name in the datasets dir, default longmemeval_s_cleaned.json>");
        output.WriteLine("           --baseline <json> --save <json>");
    }
}
