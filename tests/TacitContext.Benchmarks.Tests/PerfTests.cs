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
            ["perf", "--scales", "10", "--iterations", "1", "--warmup", "0", "--dimension", "16", "--save", savePath],
            stdout,
            stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exitCode);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(savePath));
        var scales = doc.RootElement.GetProperty("scales");
        Assert.Equal(1, scales.GetArrayLength());
        var first = scales[0];
        Assert.False(first.TryGetProperty("pages", out _));
        Assert.True(first.GetProperty("transcripts").GetInt32() > 0);
        Assert.True(first.GetProperty("chunks").GetInt32() > 0);
        Assert.True(first.GetProperty("hybridAllocBytes").GetInt64() > 0);
        Assert.True(first.GetProperty("endToEndAllocBytes").GetInt64() > 0);
        Assert.DoesNotContain("Pages", stdout.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf_refuses_a_scale_that_is_not_a_positive_number()
    {
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(["perf", "--scales", "20,0"], new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("Invalid scale value: 0", stderr.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new[] { "perf", "--unknown-flag", "1" }, "--unknown-flag")]
    [InlineData(new[] { "perf", "--iterations", "abc" }, "--iterations")]
    [InlineData(new[] { "perf", "--warmup", "-1" }, "--warmup")]
    [InlineData(new[] { "perf", "--dimension", "0" }, "--dimension")]
    [InlineData(new[] { "perf", "extra-positional" }, "extra-positional")]
    [InlineData(new[] { "perf", "--save" }, "--save")]
    public async Task Perf_rejects_unknown_flags_missing_values_positionals_and_invalid_numbers(string[] args, string expectedFragment)
    {
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(args, new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedFragment, stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perf_accepts_valid_scale_iteration_warmup_and_dimension_flags()
    {
        var savePath = Path.Combine(_root, "perf-valid.json");
        var stderr = new StringWriter();

        var exitCode = await BenchmarkApp.RunAsync(
            ["perf", "--scales", "50", "--iterations", "2", "--warmup", "1", "--dimension", "8", "--save", savePath],
            new StringWriter(),
            stderr);

        Assert.Equal("", stderr.ToString());
        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(savePath));
    }
}
