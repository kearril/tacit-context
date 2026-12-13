using System.Globalization;
using System.Text;
using ConsoleAppFramework;
using Microsoft.Extensions.Logging;
using TacitContext.Core;
using TacitContext.Core.Documents;
using TacitContext.Core.Models;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Transcripts;
using TacitContext.Host;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

/// <summary>Setting up, running and looking after the service.</summary>
internal sealed class Commands(CommandRunner run)
{
    private CliConsole Console => run.Console;

    /// <summary>TacitContext's command line. Exit codes: 0 success, 1 failed, 2 usage error.</summary>
    [Command("")]
    public Task<int> Unknown(ConsoleAppContext context) => run.Execute(() =>
    {
        throw new UsageException(context.CommandArguments is { Length: > 0 } rest
            ? $"Unknown command '{rest[0]}'. Run tacit --help to list the commands."
            : "No command given. Run tacit --help to list the commands.");
    });

    /// <summary>Print the agent's manual: the four layers, persona editing rules and every command. Needs no running service.</summary>
    [Command("guide")]
    public Task<int> Guide() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.Render(ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    private static string ResolveContextPath(TacitOptions options)
    {
        try
        {
            return Path.GetFullPath(SettingsLoader.ContextPath(options));
        }
        catch (Exception e) when (e is TacitException or IOException or UnauthorizedAccessException)
        {
            return Path.GetFullPath(Path.Combine(options.TacitHome, "context"));
        }
    }

    /// <summary>
    /// Create ~/.tacit: config.yaml with only what differs from the defaults, and the context and raw git repositories. A folder that already is a
    /// repository is used as it is; with a remote, an empty folder is cloned from it.
    /// </summary>
    /// <param name="context">Context repository folder (default ~/.tacit/context).</param>
    /// <param name="raw">Transcript repository folder (default ~/.tacit/raw).</param>
    /// <param name="contextRemote">Git address to clone the context repository from, or to set as its origin when empty.</param>
    /// <param name="rawRemote">Git address to clone the transcript repository from, or to set as its origin when empty.</param>
    [Command("init")]
    public Task<int> Init(string? context = null, string? raw = null, string? contextRemote = null, string? rawRemote = null, CancellationToken cancellationToken = default) =>
        run.Execute(async () =>
        {
            Console.Out.WriteLine(await TacitInit.RunAsync(run.Options, new InitTargets(context, raw, Remote(contextRemote), Remote(rawRemote)), cancellationToken));
            return 0;
        });

    private static string? Remote(string? remote) =>
        remote is not null && string.IsNullOrWhiteSpace(remote) ? throw new UsageException("A remote needs a git address, but the value is empty.") : remote?.Trim();

    /// <summary>
    /// Check a context repository against the v2 formats without the service: format problems, links to missing pages
    /// and v1 leftovers, one per line. Exits 0 when there are none, 1 otherwise. Only reads.
    /// </summary>
    /// <param name="context">Context repository folder (default: context.path in config.yaml).</param>
    [Command("check")]
    public Task<int> Check(string? context = null) => run.Execute(() =>
    {
        var path = context is null ? SettingsLoader.ContextPath(run.Options) : Path.GetFullPath(context);
        // The context repository is checked even when the rest of config.yaml is refused, such as a v1 config beside it.
        var configValid = true;
        if (context is null)
        {
            try
            {
                SettingsLoader.Load(run.Options);
            }
            catch (TacitException e) when (e.Error == TacitError.ConfigInvalid)
            {
                Console.Out.WriteLine(e.Message);
                configValid = false;
            }
        }
        var problems = ContextCheck.Run(path);
        foreach (var problem in problems)
            Console.Out.WriteLine(problem);
        Console.Out.WriteLine(problems.Count == 0 ? $"{path}: no problems." : $"{path}: {problems.Count} problem(s).");
        return Task.FromResult(problems.Count == 0 && configValid ? 0 : 1);
    });

    /// <summary>
    /// Run the service until Ctrl+C: the HTTP API, file watching, managed blocks, sync and transcript capture. A restart
    /// asked for through the API starts it again in this process with the saved config.yaml, or keeps the running
    /// settings when those do not start.
    /// </summary>
    [Command("serve")]
    public Task<int> Serve(CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        // What this command prints also goes to the day's log file.
        using var log = new ServeLog(run.Options.TacitHome);
        TacitSettings settings;
        try
        {
            settings = SettingsLoader.Load(run.Options);
        }
        catch (TacitException e)
        {
            log.Output.LogError("{Text}", e.Message);
            throw;
        }

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var restarts = new SemaphoreSlim(0);
        var logger = log.Factory.CreateLogger("TacitContext.Service");
        Task<Running?> Start(TacitSettings from) => StartAsync(from, http, logger, log, () => restarts.Release(), cancellationToken);
        var running = await Start(settings);
        if (running is null)
            return Busy(log, PortBusy(settings.Port));
        Announce(running, settings, log);

        try
        {
            while (true)
            {
                await restarts.WaitAsync(cancellationToken);
                // Requests that came in meanwhile are served by this one restart.
                while (restarts.Wait(0))
                {
                }
                TacitSettings next;
                try
                {
                    next = SettingsLoader.Load(run.Options);
                }
                catch (TacitException e)
                {
                    Kept(running, log, e.Message);
                    continue;
                }

                var stopping = running;
                running = null;
                await stopping.DisposeAsync();
                string? failure = null;
                try
                {
                    running = await Start(next);
                    failure = running is null ? PortBusy(next.Port) : null;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failure = e.Message;
                }

                if (running is null)
                {
                    running = await Start(settings)
                        ?? throw new TacitException(TacitError.InternalFailure, $"The restart failed ({failure}), and port {settings.Port} was taken before the running settings could start again.");
                    Kept(running, log, failure!);
                    continue;
                }

                settings = next;
                log.Output.LogInformation("{Text}", "Restarted with the saved settings.");
                Announce(running, settings, log);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (running is not null)
                await running.DisposeAsync();
        }
        return 0;
    });

    private void Announce(Running running, TacitSettings settings, ServeLog log)
    {
        var listening = $"tacit serve is listening on {running.Host.Endpoint} and port {settings.Port} of this machine's other addresses, for private networks only (no login).";
        log.Output.LogInformation("{Text}", listening);
        Console.Out.WriteLine(listening);
        if (running.Service.ListenerProblem is { } problem)
        {
            log.Output.LogWarning("{Text}", problem);
            Console.Error.WriteLine(problem);
        }
    }

    private static string PortBusy(int port) =>
        $"Port {port} is in use: tacit serve may already be running. Otherwise change server.port in config.yaml.";

    private static void Kept(Running running, ServeLog log, string why)
    {
        running.Service.RestartProblem = $"The restart kept the running settings: {why}";
        log.Output.LogWarning("{Text}", running.Service.RestartProblem);
    }

    // Null when the port is taken. The port is checked first: opening the service opens the index, and a second serve
    // must not touch the first one's.
    private async Task<Running?> StartAsync(
        TacitSettings settings, HttpClient http, ILogger logger, ServeLog log, Action restart, CancellationToken cancellationToken)
    {
        if (TacitHost.PortTaken(settings.Port))
            return null;
        var (embed, decide) = TacitService.Models(settings, http, run.Options.Time, logger);
        var service = new TacitService(settings, run.Options.Time, logger, embed, decide);
        try
        {
            service.Start();
            var host = await TacitHost.TryStartAsync(service, run.Options, settings.Port, log.Provider, settings.AllowedHosts, restart, cancellationToken);
            if (host is not null)
                return new Running(service, host);
        }
        catch
        {
            await service.DisposeAsync();
            throw;
        }
        await service.DisposeAsync();
        return null;
    }

    private sealed record Running(TacitService Service, TacitHost Host) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Service.DisposeAsync();
        }
    }

    private int Busy(ServeLog log, string message)
    {
        log.Output.LogWarning("{Text}", message);
        Console.Error.WriteLine(message);
        return 1;
    }

    /// <summary>Show the service: repositories, models, transcripts and clients.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("status")]
    public Task<int> Status(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<TacitStatus>(await api.GetAsync("status", cancellationToken), json, status => StatusText(status, Console.OutStyle)));

    private static string StatusText(TacitStatus status, TerminalStyle style)
    {
        var text = new StringBuilder();
        text.Append(style.Bold($"tacit {status.Version} on {status.Machine}"));
        if (status.Description is not null)
            text.Append(style.Dim($" ({status.Description})"));
        text.Append('\n');

        if (status.Repos.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Repositories:")).Append('\n');
            foreach (var repo in status.Repos)
            {
                var stateText = repo.State.ToString().ToLowerInvariant();
                var styledState = repo.State switch
                {
                    RepoState.Synced or RepoState.Local => style.Green(stateText),
                    RepoState.Paused => style.Red(stateText),
                    _ => style.Yellow(stateText),
                };
                text.Append("  ")
                    .Append(style.Accent(repo.Repo))
                    .Append(style.Dim($" ({repo.Path})"))
                    .Append(": ")
                    .Append(styledState);
                if (repo.Ahead > 0)
                    text.Append($", {repo.Ahead} commit{(repo.Ahead == 1 ? "" : "s")} to push");
                if (repo.Message is not null)
                    text.Append(". ").Append(repo.Message);
                text.Append('\n');
            }
        }

        text.Append('\n').Append(style.Heading("Models:")).Append('\n');
        text.Append("  ").Append(style.Accent("embedding")).Append("  ").Append(ModelLine(status.Embedding, style)).Append('\n');
        text.Append("  ").Append(style.Accent("decision")).Append("   ").Append(ModelLine(status.Decision, style)).Append('\n');

        text.Append('\n').Append(style.Heading("State:")).Append('\n');
        text.Append("  ").Append(style.Accent("transcripts")).Append("  ").Append($"{status.Transcripts} on this machine").Append('\n');

        if (status.Clients.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Clients:")).Append('\n');
            var nameWidth = Math.Clamp(status.Clients.Max(client => client.Name.Length), 8, 16);
            foreach (var client in status.Clients)
            {
                var block = client.Injected ? style.Green("block injected") : style.Yellow("block missing");
                var capture = client.Captured ? style.Green("sessions captured") : style.Dim("sessions not captured");
                text.Append("  ")
                    .Append(style.Accent(client.Name))
                    .Append(' ', Math.Max(2, nameWidth - client.Name.Length + 2))
                    .Append(client.ContextFile)
                    .Append(style.Dim(" · "))
                    .Append(block)
                    .Append(style.Dim(" · "))
                    .Append(capture)
                    .Append('\n');
            }
        }

        var notices = new List<string>();
        if (status.Listener is not null)
            notices.Add(status.Listener);
        if (status.RestartNeeded)
            notices.Add("config.yaml changed since the service started: restart it to apply the change.");
        if (status.RestartProblem is not null)
            notices.Add(status.RestartProblem);
        if (notices.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Notices:")).Append('\n');
            foreach (var notice in notices)
                text.Append("  ").Append(style.Yellow(notice)).Append('\n');
        }

        return text.ToString();
    }

    private static string ModelLine(Core.Service.ModelStatus? model, TerminalStyle style) => model is null
        ? style.Yellow("not configured; searches are refused until set on the settings page")
        : $"{model.Model} at {model.Url} " + style.Dim("(" + model.Key switch
        {
            null => "no API key",
            SecretSource.Environment => "API key from the environment",
            _ => "API key from config.yaml",
        } + ")");

    private static string RepoLine(RepoStatus repo)
    {
        var line = $"{repo.Repo} ({repo.Path}): {repo.State.ToString().ToLowerInvariant()}";
        if (repo.Ahead > 0)
            line += $", {repo.Ahead} commit{(repo.Ahead == 1 ? "" : "s")} to push";
        return repo.Message is null ? line : $"{line}. {repo.Message}";
    }

    /// <summary>
    /// Sync now: pull, then push. A paused repository says where its conflict is; resolve it with git, then sync again.
    /// Exit code 1 when a repository stays offline or paused.
    /// </summary>
    /// <param name="repo">context, raw or all.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("sync")]
    public Task<int> Sync(string repo = "all", bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        var target = Enum.TryParse<SyncTarget>(repo, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new UsageException($"Invalid --repo '{repo}'. Valid values: context, raw, all.");
        var reply = await api.SendAsync(HttpMethod.Post, "sync", new SyncBody(target), cancellationToken);
        var synced = reply.Read<SyncReply>();
        Console.Out.WriteLine(json ? reply.Json : string.Join('\n', synced.Repos.Select(RepoLine)));
        return synced.Repos.Any(status => status.State is RepoState.Offline or RepoState.Paused) ? 1 : 0;
    });

    /// <summary>Capture configured clients' sessions into raw/ now. Exit code 1 if any client plugin fails.</summary>
    /// <param name="client">Scan only this configured client.</param>
    /// <param name="force">Capture active sessions immediately without waiting for the idle window.</param>
    /// <param name="rescan">Ignore saved cursors and re-parse all current source sessions without deleting old archives.</param>
    /// <param name="dryRun">Count what a scan would capture, and write nothing.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw scan")]
    public Task<int> Scan(string? client = null, bool force = false, bool rescan = false, bool dryRun = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        var reply = await api.SendAsync(HttpMethod.Post, "raw/scan", new ScanBody(dryRun, force, rescan, client), cancellationToken);
        var scan = reply.Read<TranscriptScan>();
        if (json)
        {
            Console.Out.WriteLine(reply.Json);
        }
        else
        {
            var text = new StringBuilder();
            text.Append($"{(dryRun ? "Would add" : "Added")} {scan.Added} and {(dryRun ? "update" : "updated")} {scan.Updated} transcripts; ")
                .Append($"{scan.Skipped} skipped; {scan.Waiting} active; {scan.Redactions} secrets redacted.");
            foreach (var item in scan.Clients)
            {
                text.Append('\n').Append("  ").Append(item.Client).Append(": ");
                if (item.Error is not null)
                {
                    text.Append("error: ").Append(item.Error);
                }
                else
                {
                    text.Append($"+{item.Added} ~{item.Updated} skipped {item.Skipped} active {item.Waiting}");
                    if (item.Redactions > 0)
                        text.Append($" redacted {item.Redactions}");
                }
            }

            Console.Out.WriteLine(text.ToString());
        }

        return scan.Clients.Any(item => item.Error is not null) ? 1 : 0;
    });

    /// <summary>Clear captured transcripts on this machine: one session by id, one client, or all of this machine's archives. Requires --yes.</summary>
    /// <param name="id">Single transcript id (&lt;machine&gt;/&lt;client&gt;/&lt;YYYY-MM&gt;/&lt;session&gt;, with or without raw:).</param>
    /// <param name="client">Clear all transcripts and watermarks for this client on this machine.</param>
    /// <param name="yes">Confirm destructive deletion on this machine.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw clear")]
    public Task<int> RawClear([Argument] string? id = null, string? client = null, bool yes = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (id is not null && client is not null)
            throw new UsageException("Specify either an id or --client, not both.");
        if (!yes)
        {
            var target = id is not null ? $"session {id}" : client is not null ? $"all {client} sessions on this machine" : "all sessions on this machine";
            throw new UsageException($"Refusing to clear {target} without --yes. Pass --yes to confirm.");
        }

        return run.Print<RawClearResult>(
            await api.SendAsync(HttpMethod.Post, "raw/clear", new ClearRawBody(id, client), cancellationToken), json,
            result => $"Cleared {result.Removed} transcript{(result.Removed == 1 ? "" : "s")} ({result.Scope}).");
    });

    /// <summary>Rebuild this machine's index, cache/index.db, from context/ and raw/.</summary>
    [Command("reindex")]
    public Task<int> Reindex(CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<ReindexReply>(await api.PostAsync("reindex", cancellationToken), json: false,
            counts => $"Indexed {counts.Pages} pages and {counts.Transcripts} transcripts; vectors follow in the background."));

    /// <summary>
    /// Send one fixed request to each model in config.yaml and report its latency. Needs no running service. Exit code
    /// 1 when a model fails or config.yaml does not load.
    /// </summary>
    [Command("probe")]
    public Task<int> Probe(CancellationToken cancellationToken = default) => ProbeAsync(null, cancellationToken);

    /// <summary>Probe the embedding model in config.yaml.</summary>
    [Command("probe embedding")]
    public Task<int> ProbeEmbedding(CancellationToken cancellationToken = default) => ProbeAsync(ModelRole.Embedding, cancellationToken);

    /// <summary>Probe the decision model in config.yaml.</summary>
    [Command("probe decision")]
    public Task<int> ProbeDecision(CancellationToken cancellationToken = default) => ProbeAsync(ModelRole.Decision, cancellationToken);

    private Task<int> ProbeAsync(ModelRole? only, CancellationToken cancellationToken) => run.Execute(async () =>
    {
        var results = await ModelProbe.RunAsync(SettingsLoader.Load(run.Options), only, run.Options.Time, cancellationToken);
        var style = Console.OutStyle;
        foreach (var result in results)
            Console.Out.WriteLine(ProbeLine(result, style));
        return results.All(result => result.Outcome == ProbeOutcome.Succeeded) ? 0 : 1;
    });

    private static string ProbeLine(ProbeResult result, TerminalStyle style)
    {
        var name = ModelRoles.Name(result.Role);
        var prefix = $"{style.Accent(name)}:";
        var elapsed = result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
        if (result.Outcome == ProbeOutcome.Succeeded)
            return $"{prefix} {style.Green($"ok in {elapsed} ms")}";
        if (result.Outcome == ProbeOutcome.NotConfigured)
            return $"{prefix} {style.Yellow("not configured")}";
        var reason = result.Failure switch
        {
            ProbeFailure.HttpStatus => $"HTTP {result.StatusCode}",
            ProbeFailure.WrongFormat => "the answer is not in the expected format",
            ProbeFailure.Timeout => "no answer in time",
            _ => "could not connect",
        };
        var tail = string.IsNullOrWhiteSpace(result.ResponseBody) ? "" : $": {result.ResponseBody.Trim()}";
        return $"{prefix} {style.Red($"failed after {elapsed} ms ({reason})")}{tail}";
    }
}
