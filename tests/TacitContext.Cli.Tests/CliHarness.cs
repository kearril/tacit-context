using System.Net;
using System.Net.Sockets;
using System.Text;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Tests;
using TacitContext.Host;

namespace TacitContext.Cli.Tests;

/// <summary>
/// A throwaway home with both repositories, a config whose models are a <see cref="ModelDouble"/>, and the service
/// running in-process on a free port, as `tacit serve` runs it.
/// </summary>
internal sealed class CliHarness : IAsyncDisposable
{
    private TacitService? _service;
    private TacitHost? _host;
    private HttpClient? _http;

    public TestHome Home { get; } = new() { HostName = "workstation" };

    public ModelDouble Models { get; } = new();

    public int Port { get; } = FreePort();

    public string Context => Path.Combine(Home.TacitHome, "context");

    public string Raw => Path.Combine(Home.TacitHome, "raw");

    public string ContextFile => Path.Combine(Home.UserHome, "CLAUDE.md");

    public string Config => $"""
        server:
          port: {Port}
        machine:
          name: workstation
        clients:
          - name: claude
            contextFile: ~/CLAUDE.md
        models:
          embedding: {"{"} url: '{Models.EmbeddingUrl}', model: double-embedding {"}"}
          decision: {"{"} url: '{Models.DecisionUrl}', model: double-decision, apiKey: test-key {"}"}

        """;

    /// <summary>Runs `tacit init`'s work and writes <see cref="Config"/>.</summary>
    public async Task InitAsync()
    {
        await TacitInit.RunAsync(Home.Options(), new InitTargets(), CancellationToken.None);
        File.WriteAllText(Path.Combine(Home.TacitHome, "config.yaml"), Config.ReplaceLineEndings("\n"));
    }

    /// <summary>Writes a file into a repository and commits it, as a user would.</summary>
    public static void Commit(string repository, string relativePath, string text)
    {
        var path = Path.Combine(repository, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        TestHome.Git(repository, "add", "--", relativePath);
        TestHome.Git(repository, "commit", "-q", "-m", "test: " + relativePath);
    }

    /// <summary>Writes multiple files into a repository and commits them in one batch.</summary>
    public static void CommitAll(string repository, params (string RelativePath, string Text)[] files)
    {
        foreach (var (relativePath, text) in files)
        {
            var path = Path.Combine(repository, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        TestHome.Git(repository, "add", ".");
        TestHome.Git(repository, "commit", "-q", "-m", "test: batch");
    }

    public async Task StartServiceAsync()
    {
        var settings = SettingsLoader.Load(Home.Options());
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var (embed, decide) = TacitService.Models(settings, _http, Home.Clock, NullLogger.Instance);
        _service = new TacitService(settings, Home.Clock, NullLogger.Instance, embed, decide);
        _host = await TacitHost.TryStartAsync(_service, Home.Options(), Port, IPAddress.Loopback, NullLoggerProvider.Instance, TacitHost.IsLoopback)
            ?? throw new InvalidOperationException($"Port {Port} is in use.");
        // The watcher is left off: the tests change context only through the service. Wait for the startup pull/scan to
        // settle so tests that commit directly to context/ or raw/ cannot race with it on .git/index.lock.
        _service.Start(watch: false);
        await IdleAsync();
    }

    /// <summary>Waits for the service's background work, such as refreshing the context files after a write.</summary>
    public Task IdleAsync() => _service?.IdleAsync() ?? Task.CompletedTask;

    public Task<CliResult> RunAsync(params string[] args) => RunAsync(args, outColor: false);

    public async Task<CliResult> RunAsync(
        string[] args,
        bool outColor = false,
        bool errorColor = false,
        int width = TerminalStyle.DefaultWidth,
        bool? outInteractive = null,
        bool? errorInteractive = null,
        bool unicode = true,
        CancellationToken cancellationToken = default)
    {
        var stdout = new CapturedText();
        var stderr = new CapturedText();
        var console = new CliConsole(stdout, stderr, outColor, errorColor, width, outInteractive, errorInteractive, unicode);
        var exitCode = await CommandLine.RunAsync(args, Home.Options(), console, cancellationToken);
        return new CliResult(exitCode, stdout.Text, stderr.Text);
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
            await _host.DisposeAsync();
        if (_service is not null)
            await _service.DisposeAsync();
        _http?.Dispose();
        Models.Dispose();
        Home.Dispose();
    }
}

internal sealed record CliResult(int ExitCode, string Stdout, string Stderr);

internal sealed class CapturedText : TextWriter
{
    private readonly StringBuilder _text = new();

    public override Encoding Encoding => Encoding.UTF8;

    public string Text { get { lock (_text) return _text.ToString(); } }

    public override void Write(char value) { lock (_text) _text.Append(value); }

    public override void Write(string? value) { lock (_text) _text.Append(value); }
}

// ConsoleAppFramework keeps its output writers and the exit code in static state, so CLI tests run one at a time.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CliCollection
{
    public const string Name = "CLI";
}
