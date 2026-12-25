using TacitContext.Core;

namespace TacitContext.Benchmarks;

/// <summary>Resolved HTTP endpoint configuration for an auxiliary model used during a benchmark run.</summary>
internal sealed record ModelEndpoint(Uri Url, string Model, string? ApiKey, ModelProvider Provider, string? QueryPrefix = null)
{
    public static ModelEndpoint Generic(Uri url, string model, string? apiKey = null, string? queryPrefix = null) =>
        new(url, model, apiKey, ModelProvider.Generic, queryPrefix);
}

/// <summary>Default workspace paths for the benchmark corpus, model cache and output snapshots.</summary>
internal static class BenchmarkPaths
{
    public static string BenchmarksRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "benchmarks", "corpus");
            if (Directory.Exists(candidate))
                return Path.Combine(dir.FullName, "benchmarks");
            dir = dir.Parent;
        }
        return Path.Combine(Directory.GetCurrentDirectory(), "benchmarks");
    }

    public static string DefaultCorpusDir() => Path.Combine(BenchmarksRoot(), "corpus");

    public static string DefaultCacheDir() => Path.Combine(BenchmarksRoot(), ".cache");

    public static string DefaultResultsDir() => Path.Combine(BenchmarksRoot(), "results");

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of throwaway temp directories.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of throwaway temp directories.
        }
    }
}

internal static class BenchmarkStats
{
    public static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The value at <paramref name="quantile"/> of an ascending list, by the nearest-rank method.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double quantile)
    {
        if (sorted.Count == 0)
            return 0;
        var index = Math.Clamp((int)Math.Ceiling(quantile * sorted.Count) - 1, 0, sorted.Count - 1);
        return sorted[index];
    }
}
