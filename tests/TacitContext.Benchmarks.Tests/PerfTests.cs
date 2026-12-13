using System.Text.Json;

namespace TacitContext.Benchmarks.Tests;

public sealed class PerfTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tacit-perf-test-" + Guid.NewGuid().ToString("N")[..8]);

    public PerfTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Perf_measures_sync_full_text_hybrid_and_end_to_end_search_at_each_scale()
    {
        var savePath = Path.Combine(_root, "perf.json");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(
            ["perf", "--scales", "20,40", "--iterations", "2", "--warmup", "1", "--dimension", "16", "--save", savePath],
            stdout,
            stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(savePath));
        var scales = doc.RootElement.GetProperty("scales");
        Assert.Equal(2, scales.GetArrayLength());
        var first = scales[0];
        Assert.Equal(10, first.GetProperty("pages").GetInt32());
        Assert.Equal(5, first.GetProperty("transcripts").GetInt32());
        Assert.True(first.GetProperty("chunks").GetInt32() >= 15);
        Assert.True(scales[1].GetProperty("chunks").GetInt32() > first.GetProperty("chunks").GetInt32());
        Assert.True(first.GetProperty("hybridAllocBytes").GetInt64() > 0);
        Assert.True(first.GetProperty("endToEndAllocBytes").GetInt64() > 0);
        Assert.Contains("FTS5", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("Hybrid", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains("EndToEnd", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf_refuses_a_scale_that_is_not_a_positive_number()
    {
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(["perf", "--scales", "20,0"], new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("Invalid scale value: 0", stderr.ToString(), StringComparison.Ordinal);
    }
}
