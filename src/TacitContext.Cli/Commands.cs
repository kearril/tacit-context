using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using Microsoft.Extensions.Logging;
using TacitContext.Cli.Service;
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
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RestartAttemptTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RestartPollInterval = TimeSpan.FromMilliseconds(100);

    private CliConsole Console => run.Console;

    /// <summary>TacitContext's command line. Exit codes: 0 success, 1 failed, 2 usage error.</summary>
    [Command("")]
    public Task<int> Unknown(ConsoleAppContext context) => run.Execute(() =>
    {
        throw new UsageException(context.CommandArguments is { Length: > 0 } rest
            ? $"Unknown command '{rest[0]}'."
            : "No command given.");
    });

    /// <summary>Print the offline guide for explaining TacitContext and daily usage to users. Needs no running service.</summary>
    [Command("docs how-to-use")]
    public Task<int> DocsHowToUse() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderHowToUse(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    /// <summary>Print the offline agent reference for searching and inspecting pages and transcripts. Needs no running service.</summary>
    [Command("docs how-to-search")]
    public Task<int> DocsHowToSearch() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderSearch(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    /// <summary>Print the offline agent reference for creating, updating and validating context. Needs no running service.</summary>
    [Command("docs how-to-write")]
    public Task<int> DocsHowToWrite() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderWrite(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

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
            var targets = new InitTargets(context, raw, Remote(contextRemote), Remote(rawRemote));
            var hasRemote = targets.ContextRemote is not null || targets.RawRemote is not null;
            var report = hasRemote
                ? await run.SpinAsync("Initializing repositories...", json: false, () => TacitInit.RunAsync(run.Options, targets, cancellationToken))
                : await TacitInit.RunAsync(run.Options, targets, cancellationToken);
            Console.Out.WriteLine(FormatInitReport(report, Console.OutStyle));
            return 0;
        });

    private static string FormatInitReport(string report, TerminalStyle style)
    {
        if (!style.Interactive)
            return report;

        var lines = report.ReplaceLineEndings("\n").Split('\n');
        var formatted = new StringBuilder(report.Length + 64);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                formatted.Append('\n');
            var line = lines[i];
            if (line.StartsWith("Next:", StringComparison.Ordinal))
                formatted.Append(style.Dim(line));
            else if (line.Length > 0)
                formatted.Append(style.Ok(line));
        }
        return formatted.ToString();
    }

    private static string? Remote(string? remote) =>
        remote is not null && string.IsNullOrWhiteSpace(remote) ? throw new UsageException("A remote needs a git address, but the value is empty.") : remote?.Trim();

    /// <summary>
    /// Check a context repository (and config.yaml when --context is omitted) without the service: format problems,
    /// links to missing pages, invalid apply-tag prefixes and secrets. Exits 0 when there are none, 1 otherwise. Only reads.
    /// </summary>
    /// <param name="context">Context repository folder (default: context.path in config.yaml).</param>
    /// <param name="json">Print machine-readable JSON.</param>
    [Command("check")]
    public Task<int> Check(string? context = null, bool json = false) => run.Execute(() =>
    {
        string path;
        IReadOnlyList<string> configProblems;
        if (context is not null)
        {
            path = Path.GetFullPath(context);
            configProblems = [];
        }
        else
        {
            (var resolved, configProblems) = SettingsLoader.CheckConfig(run.Options);
            path = Path.GetFullPath(resolved);
        }

        var problems = ContextCheck.Run(path);
        var total = configProblems.Count + problems.Count;
        var ok = total == 0;
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new CheckReply(path, ok, configProblems, problems), CliJson.Default.CheckReply));
        }
        else if (Console.OutStyle.Interactive)
        {
            var style = Console.OutStyle;
            if (configProblems.Count > 0)
            {
                Console.Out.WriteLine(style.Bold($"{SettingsLoader.PathOf(run.Options.TacitHome)}:"));
                foreach (var problem in configProblems)
                    Console.Out.WriteLine($"  {style.FailIcon} {problem}");
            }
            if (problems.Count > 0)
            {
                if (configProblems.Count > 0)
                {
                    Console.Out.WriteLine();
                    Console.Out.WriteLine(style.Bold($"{path}:"));
                }
                foreach (var problem in problems)
                    Console.Out.WriteLine($"  {style.FailIcon} {problem}");
            }
            if (!ok)
                Console.Out.WriteLine();
            Console.Out.WriteLine(ok
                ? $"{style.OkIcon} {path}: no problems."
                : $"{style.FailIcon} {style.Red($"{path}: {total} problem(s).")}");
        }
        else
        {
            if (configProblems.Count > 0)
            {
                Console.Out.WriteLine($"{SettingsLoader.PathOf(run.Options.TacitHome)}:");
                foreach (var problem in configProblems)
                    Console.Out.WriteLine($"  - {problem}");
            }
            foreach (var problem in problems)
                Console.Out.WriteLine(problem);
            Console.Out.WriteLine(ok ? $"{path}: no problems." : $"{path}: {total} problem(s).");
        }

        return Task.FromResult(ok ? 0 : 1);
    });

    /// <summary>
    /// Run the service until Ctrl+C or a loopback shutdown request: the HTTP API, file watching, managed blocks, sync and
    /// transcript capture. A restart asked for through the API starts it again in this process with the saved config.yaml,
    /// or keeps the running settings when those do not start.
    /// </summary>
    [Command("serve")]
    public Task<int> Serve(bool managed = false, string? home = null, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var effectiveOptions = run.Options with
        {
            TacitHome = string.IsNullOrWhiteSpace(home) ? run.Options.TacitHome : Path.GetFullPath(home),
            ServiceManaged = run.Options.ServiceManaged || managed,
        };
        if (effectiveOptions.ServiceManaged && OperatingSystem.IsWindows())
            WindowsConsole.HideIfStandalone();

        // What this command prints also goes to the day's log file.
        using var log = new ServeLog(effectiveOptions.TacitHome);
        TacitSettings settings;
        try
        {
            settings = SettingsLoader.Load(effectiveOptions);
        }
        catch (TacitException e)
        {
            log.Output.LogError("{Text}", e.Message);
            throw;
        }

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var restarts = new SemaphoreSlim(0);
        using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var serveToken = shutdownCts.Token;
        var logger = log.Factory.CreateLogger("TacitContext.Service");
        var generation = 0;
        var appliedGeneration = 0;
        Task<Running?> Start(TacitSettings from, int appliedGen, int gen, string? restartProblem = null) =>
            StartAsync(effectiveOptions, from, appliedGen, gen, restartProblem, http, logger, log,
                () => restarts.Release(),
                () =>
                {
                    try { shutdownCts.Cancel(); }
                    catch (ObjectDisposedException) { }
                },
                serveToken);
        var running = await Start(settings, appliedGeneration, generation);
        if (running is null)
            return Busy(log, PortBusy(settings.Port));
        Announce(running, settings, log);

        try
        {
            while (true)
            {
                await restarts.WaitAsync(serveToken);
                // Requests that came in meanwhile are served by this one restart.
                while (restarts.Wait(0))
                {
                }
                generation++;
                TacitSettings next;
                try
                {
                    next = SettingsLoader.Load(effectiveOptions);
                }
                catch (TacitException e)
                {
                    Kept(running, log, e.Message, generation);
                    continue;
                }

                var stopping = running;
                running = null;
                await stopping.DisposeAsync();
                string? failure = null;
                try
                {
                    running = await Start(next, generation, generation);
                    failure = running is null ? PortBusy(next.Port) : null;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    failure = e.Message;
                }

                if (running is null)
                {
                    var problem = $"The restart kept the running settings: {failure!}";
                    running = await Start(settings, appliedGeneration, generation, problem)
                        ?? throw new TacitException(TacitError.InternalFailure, $"The restart failed ({failure}), and port {settings.Port} was taken before the running settings could start again.");
                    log.Output.LogWarning("{Text}", problem);
                    continue;
                }

                settings = next;
                appliedGeneration = generation;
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

    private static void Kept(Running running, ServeLog log, string why, int generation)
    {
        var problem = $"The restart kept the running settings: {why}";
        running.Service.RecordRestartRollback(generation, problem);
        log.Output.LogWarning("{Text}", problem);
    }

    // Null when the port is taken. The port is checked first: opening the service opens the index, and a second serve
    // must not touch the first one's.
    private async Task<Running?> StartAsync(
        TacitOptions effectiveOptions, TacitSettings settings, int appliedGeneration, int generation, string? restartProblem,
        HttpClient http, ILogger logger, ServeLog log, Action restart, Action shutdown, CancellationToken cancellationToken)
    {
        if (TacitHost.PortTaken(settings.Port))
            return null;
        var (embed, decide) = TacitService.Models(settings, http, effectiveOptions.Time, logger);
        var service = new TacitService(settings, effectiveOptions.Time, logger, embed, decide, effectiveOptions.ServiceManaged);
        service.SetRestartState(appliedGeneration, generation, restartProblem);
        try
        {
            service.Start();
            var host = await TacitHost.TryStartAsync(service, effectiveOptions, settings.Port, log.Provider, settings.AllowedHosts, restart, shutdown, cancellationToken);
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
        return run.Error(message);
    }

    /// <summary>Reload config.yaml in the running service and wait until the reload applies or rolls back.</summary>
    /// <param name="json">Print machine-readable JSON.</param>
    [Command("restart")]
    public Task<int> Restart(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        var (ok, message) = await run.SpinAsync("Restarting service...", json, async () =>
        {
            var before = (await api.GetAsync("status", cancellationToken)).Read<TacitStatus>().Generation;
            await api.PostAsync("restart", cancellationToken);

            // Wall-clock timeout matches ServiceClient and avoids stalling under FixedTime in end-to-end tests.
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                var remaining = RestartTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    break;
                await Task.Delay(remaining < RestartPollInterval ? remaining : RestartPollInterval, cancellationToken);
                remaining = RestartTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                    break;

                TacitStatus? status = null;
                try
                {
                    using var pollCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    pollCts.CancelAfter(remaining < RestartAttemptTimeout ? remaining : RestartAttemptTimeout);
                    status = (await api.GetAsync("status", pollCts.Token)).Read<TacitStatus>();
                }
                catch (ServiceException) when (!cancellationToken.IsCancellationRequested)
                {
                    // The listener is briefly down while swapping instances; keep polling until timeout.
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // A single poll stalled on a closing listener; retry until the overall RestartTimeout elapses.
                }

                if (status is not null && status.Generation > before)
                {
                    return status.RestartProblem is { } problem
                        ? (false, problem)
                        : (true, "Restarted with the saved settings.");
                }
            }

            return (false, "Timed out waiting for the service to finish restarting; check `tacit status` or the service logs.");
        });

        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(
                new CliRestartReply(ok, message, ok ? null : message),
                CliJson.Default.CliRestartReply));
            return ok ? 0 : 1;
        }

        if (!ok)
            return run.Error(message);

        Console.Out.WriteLine(Console.OutStyle.Ok(message));
        return 0;
    });

    /// <summary>Show the service: paths, repositories, models, context counts, index coverage and clients.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("status")]
    public Task<int> Status(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<TacitStatus>(await api.GetAsync("status", cancellationToken), json, status => StatusText(status, Console.OutStyle, run.Options.Time.GetUtcNow())));

    private static string StatusText(TacitStatus status, TerminalStyle style, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append(style.Bold($"tacit {status.Version} on {status.Machine}"));
        if (status.Description is not null)
            text.Append(style.Dim($" ({status.Description})"));
        text.Append('\n');
        text.Append("  ").Append(style.Dim("config")).Append("  ").Append(status.Files.Config).Append('\n');
        text.Append("  ").Append(style.Dim("logs")).Append("    ").Append(status.Files.Logs).Append('\n');

        if (status.Repos.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Repositories:")).Append('\n');
            foreach (var repo in status.Repos)
                text.Append(FormatRepoLine(repo, style, showPulled: false, indent: "  ")).Append('\n');
        }

        text.Append('\n').Append(style.Heading("Models:")).Append('\n');
        AppendModelLine(text, "embedding", "  ", status.Embedding, style);
        AppendModelLine(text, "decision", "   ", status.Decision, style);

        var ctx = status.Context;
        var indexLine = FormatIndexLine(ctx, status.Embedding is not null, style);
        text.Append('\n').Append(style.Heading("Context:")).Append('\n');
        text.Append("  ").Append(style.Accent("pages")).Append("        ").Append(ctx.Pages).Append('\n');
        text.Append("  ").Append(style.Accent("workstreams")).Append("  ").Append($"{ctx.ActiveWorkstreams} active ({ctx.TotalWorkstreams} total)").Append('\n');
        text.Append("  ").Append(style.Accent("transcripts")).Append("  ").Append($"{status.Transcripts} on this machine ({ctx.TotalTranscripts} total)").Append('\n');
        text.Append("  ").Append(style.Accent("index")).Append("        ").Append(indexLine).Append('\n');

        if (status.Clients.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Clients:")).Append('\n');
            var nameWidth = Math.Clamp(status.Clients.Max(client => TerminalStyle.DisplayWidth(client.Name)), 8, 16);
            foreach (var client in status.Clients)
            {
                var (capture, errorLine) = FormatClientCapture(client, status.ScanMinutes, style, now);
                if (style.Interactive)
                {
                    var block = client.Injected
                        ? $"{style.OkIcon} {style.Green("block injected")}"
                        : $"{style.WarnIcon} {style.Yellow("block missing")}";
                    text.Append("  ")
                        .Append(style.Accent(client.Name))
                        .Append(' ', Math.Max(2, nameWidth - TerminalStyle.DisplayWidth(client.Name) + 2))
                        .Append(style.Dim(client.ContextFile))
                        .Append('\n')
                        .Append("  ").Append(style.Dim(style.Branch)).Append(' ')
                        .Append(block)
                        .Append(style.Dim(style.Dot))
                        .Append(capture)
                        .Append('\n');
                    if (errorLine is not null)
                        text.Append("     ").Append(style.Red(style.Branch)).Append(' ').Append(errorLine).Append('\n');
                }
                else
                {
                    var block = client.Injected ? style.Green("block injected") : style.Yellow("block missing");
                    text.Append("  ")
                        .Append(style.Accent(client.Name))
                        .Append(' ', Math.Max(2, nameWidth - TerminalStyle.DisplayWidth(client.Name) + 2))
                        .Append(client.ContextFile)
                        .Append(style.Dim(" · "))
                        .Append(block)
                        .Append(style.Dim(" · "))
                        .Append(capture)
                        .Append('\n');
                    if (errorLine is not null)
                        text.Append("    ").Append(errorLine).Append('\n');
                }
            }
        }

        var notices = new List<string>();
        if (status.Listener is not null)
            notices.Add(status.Listener);
        if (status.RestartNeeded)
            notices.Add("config.yaml changed since the service started: run `tacit restart` to apply.");
        if (status.RestartProblem is not null)
            notices.Add(status.RestartProblem);
        if (notices.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Notices:")).Append('\n');
            foreach (var notice in notices)
            {
                text.Append("  ");
                if (style.Interactive)
                    text.Append(style.WarnIcon).Append(' ');
                text.Append(style.Yellow(notice)).Append('\n');
            }
        }

        return text.ToString();
    }

    private static string FormatIndexLine(ContextStatus ctx, bool hasEmbedding, TerminalStyle style)
    {
        if (!style.Interactive || ctx.TotalChunks <= 0)
        {
            var plain = $"{ctx.EmbeddedChunks}/{ctx.TotalChunks} chunks embedded";
            if (hasEmbedding && ctx.TotalChunks > ctx.EmbeddedChunks)
                plain += $" ({ctx.TotalChunks - ctx.EmbeddedChunks} pending)";
            return plain;
        }

        var bar = style.ProgressBar(ctx.EmbeddedChunks, ctx.TotalChunks);
        var counts = $"{ctx.EmbeddedChunks}/{ctx.TotalChunks} chunks embedded";
        var pending = hasEmbedding && ctx.TotalChunks > ctx.EmbeddedChunks
            ? " " + style.Dim($"({ctx.TotalChunks - ctx.EmbeddedChunks} pending)")
            : "";
        return $"{bar}  {counts}{pending}";
    }

    private static void AppendModelLine(StringBuilder text, string role, string pad, Core.Service.ModelStatus? model, TerminalStyle style)
    {
        text.Append("  ");
        if (style.Interactive)
            text.Append(model is null ? style.WarnIcon : style.OkIcon).Append(' ');
        text.Append(style.Accent(role)).Append(pad).Append(ModelLine(model, style)).Append('\n');
    }

    private static (string Summary, string? ErrorLine) FormatClientCapture(
        ClientStatus client, int scanMinutes, TerminalStyle style, DateTimeOffset now)
    {
        if (!client.Captured)
        {
            var summary = style.Dim("sessions not captured");
            return (style.Interactive ? $"{style.IdleIcon} {summary}" : summary, null);
        }

        var run = client.Capture;
        if (run?.LastError is { Length: > 0 } lastError)
        {
            var runRel = RelativeTime(run.LastRunAt, now);
            var okRel = RelativeTime(run.LastOkAt, now);
            var detail = (runRel, okRel) switch
            {
                ({ } r, { } o) => $"{r}; last ok {o}",
                ({ } r, null) => r,
                (null, { } o) => $"last ok {o}",
                _ => null,
            };
            var summary = style.Red(detail is null ? "capture failed" : $"capture failed ({detail})");
            return (style.Interactive ? $"{style.FailIcon} {summary}" : summary, $"{style.Red("error:")} {lastError}");
        }

        if (run?.LastOkAt is { Length: > 0 })
        {
            var okRel = RelativeTime(run.LastOkAt, now) ?? "just now";
            var newRel = RelativeTime(run.LastCapturedAt, now);
            var detail = newRel is not null ? $"ok {okRel}, last new {newRel}" : $"ok {okRel}, no new yet";
            if (scanMinutes == 0)
                detail += "; auto-scan off";
            var summary = style.Green($"captured ({detail})");
            return (style.Interactive ? $"{style.OkIcon} {summary}" : summary, null);
        }

        var idle = style.Dim(scanMinutes == 0 ? "captured (auto-scan off)" : "captured (not scanned yet)");
        return (style.Interactive ? $"{style.IdleIcon} {idle}" : idle, null);
    }

    private static string? RelativeTime(string? iso, DateTimeOffset now)
    {
        if (iso is null || !DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return null;
        var elapsed = now - parsed;
        if (elapsed < TimeSpan.FromMinutes(1))
            return "just now";
        if (elapsed < TimeSpan.FromHours(1))
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes}m ago");
        if (elapsed < TimeSpan.FromDays(1))
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}h ago");
        return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalDays}d ago");
    }

    private static string ModelLine(Core.Service.ModelStatus? model, TerminalStyle style) => model is null
        ? style.Yellow("not configured; set in config.yaml (raw find still works)")
        : $"{model.Model} at {model.Url} " + style.Dim("(" + model.Key switch
        {
            null => "no API key",
            SecretSource.Environment => "API key from the environment",
            _ => "API key from config.yaml",
        } + ")");

    private static string FormatRepoLine(RepoStatus repo, TerminalStyle style, bool showPulled, string indent = "")
    {
        var stateText = repo.State.ToString().ToLowerInvariant();
        var styledState = repo.State switch
        {
            RepoState.Synced or RepoState.Local => style.Green(stateText),
            RepoState.Paused => style.Red(stateText),
            _ => style.Yellow(stateText),
        };
        var line = new StringBuilder();
        line.Append(indent);
        if (style.Interactive)
        {
            var icon = repo.State switch
            {
                RepoState.Synced or RepoState.Local => style.OkIcon,
                RepoState.Paused => style.FailIcon,
                _ => style.WarnIcon,
            };
            line.Append(icon).Append(' ');
        }

        line.Append(style.Accent(repo.Repo))
            .Append(style.Dim($" ({repo.Path})"))
            .Append(": ")
            .Append(styledState);
        if (showPulled && repo.Pulled)
            line.Append(", pulled");
        if (repo.Ahead > 0)
            line.Append($", {repo.Ahead} commit{(repo.Ahead == 1 ? "" : "s")} to push");
        if (repo.Message is not null)
        {
            if (style.Interactive)
                line.Append('\n').Append(indent).Append("  ").Append(style.Dim(style.Branch)).Append(' ').Append(repo.Message);
            else
                line.Append(". ").Append(repo.Message);
        }
        return line.ToString();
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
        var target = repo.ToLowerInvariant() switch
        {
            "all" => SyncTarget.All,
            "context" => SyncTarget.Context,
            "raw" => SyncTarget.Raw,
            _ => throw new UsageException($"Invalid --repo '{repo}'. Valid values: context, raw, all."),
        };
        var label = target == SyncTarget.All ? "Syncing repositories..." : $"Syncing {repo.ToLowerInvariant()}...";
        var reply = await run.SpinAsync(label, json, () => api.SendAsync(HttpMethod.Post, "sync", new SyncBody(target), cancellationToken));
        var synced = reply.Read<SyncReply>();
        Console.Out.WriteLine(json
            ? reply.Json
            : string.Join('\n', synced.Repos.Select(status => FormatRepoLine(status, Console.OutStyle, showPulled: true))));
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
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new UsageException("--client must not be blank.");
        var verb = dryRun ? "Checking" : "Scanning";
        var label = string.IsNullOrWhiteSpace(client) ? $"{verb} transcripts..." : $"{verb} {client} transcripts...";
        var reply = await run.SpinAsync(label, json, () => api.SendAsync(HttpMethod.Post, "raw/scan", new ScanBody(dryRun, force, rescan, client), cancellationToken));
        var scan = reply.Read<TranscriptScan>();
        if (json)
        {
            Console.Out.WriteLine(reply.Json);
        }
        else if (Console.OutStyle.Interactive)
        {
            Console.Out.WriteLine(FormatScanInteractive(scan, dryRun, Console.OutStyle));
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

    private static string FormatScanInteractive(TranscriptScan scan, bool dryRun, TerminalStyle style)
    {
        var hasError = scan.Clients.Any(item => item.Error is not null);
        var text = new StringBuilder();
        text.Append(hasError ? style.FailIcon : style.OkIcon).Append(' ')
            .Append($"{(dryRun ? "Would add" : "Added")} {scan.Added} and {(dryRun ? "update" : "updated")} {scan.Updated} transcripts; ")
            .Append($"{scan.Skipped} skipped; {scan.Waiting} active; {scan.Redactions} secrets redacted.");

        if (scan.Clients.Count == 0)
            return text.ToString();

        var hasRedactions = scan.Clients.Any(item => item.Redactions > 0);
        var columns = new List<TableColumn>
        {
            new("CLIENT"),
            new("ADDED", RightAlign: true),
            new("UPDATED", RightAlign: true),
            new("SKIPPED", RightAlign: true),
            new("ACTIVE", RightAlign: true),
        };
        if (hasRedactions)
            columns.Add(new("REDACTED", RightAlign: true));

        var rows = new List<TableRow>(scan.Clients.Count);
        foreach (var item in scan.Clients)
        {
            if (item.Error is not null)
            {
                var cells = new List<TableCell>
                {
                    TableCell.Styled($"{style.FailIcon} {style.Accent(item.Client)}"),
                    new("error", style.Red),
                    TableCell.Empty,
                    TableCell.Empty,
                    TableCell.Empty,
                };
                if (hasRedactions)
                    cells.Add(TableCell.Empty);
                rows.Add(new TableRow(cells, $"  {style.Red(style.Branch)} {item.Error}"));
                continue;
            }

            var okCells = new List<TableCell>
            {
                TableCell.Styled($"{style.OkIcon} {style.Accent(item.Client)}"),
                new($"+{item.Added}", item.Added > 0 ? style.Green : style.Dim),
                new($"~{item.Updated}", item.Updated > 0 ? style.Accent : style.Dim),
                new(item.Skipped.ToString(CultureInfo.InvariantCulture), style.Dim),
                new(item.Waiting.ToString(CultureInfo.InvariantCulture), item.Waiting > 0 ? style.Yellow : style.Dim),
            };
            if (hasRedactions)
                okCells.Add(new(item.Redactions.ToString(CultureInfo.InvariantCulture), item.Redactions > 0 ? style.Yellow : style.Dim));
            rows.Add(new TableRow(okCells));
        }

        text.Append('\n');
        style.AppendTable(text, columns, rows, indent: 2);
        return text.ToString().TrimEnd();
    }

    /// <summary>Clear captured transcripts on this machine: one session by id, one client, or all of this machine's archives. Requires --yes.</summary>
    /// <param name="id">Single transcript id (&lt;machine&gt;/&lt;client&gt;/&lt;YYYY-MM&gt;/&lt;session&gt;, with or without raw:).</param>
    /// <param name="client">Clear all transcripts and watermarks for this client on this machine.</param>
    /// <param name="yes">Confirm destructive deletion on this machine.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw clear")]
    public Task<int> RawClear([Argument] string? id = null, string? client = null, bool yes = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (id is not null && string.IsNullOrWhiteSpace(id))
            throw new UsageException("id must not be blank.");
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new UsageException("--client must not be blank.");
        if (id is not null && client is not null)
            throw new UsageException("Specify either an id or --client, not both.");
        if (!yes)
        {
            var target = id is not null ? $"session {id}" : client is not null ? $"all {client} sessions on this machine" : "all sessions on this machine";
            throw new UsageException($"Refusing to clear {target} without --yes. Pass --yes to confirm.");
        }

        return run.Print<RawClearResult>(
            await api.SendAsync(HttpMethod.Post, "raw/clear", new ClearRawBody(id, client), cancellationToken), json,
            result => Console.OutStyle.Ok($"Cleared {result.Removed} transcript{(result.Removed == 1 ? "" : "s")} ({result.Scope})."));
    });

    /// <summary>Rebuild this machine's index, cache/index.db, from context/ and raw/.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("reindex")]
    public Task<int> Reindex(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<ReindexReply>(
            await run.SpinAsync("Rebuilding index...", json, () => api.PostAsync("reindex", cancellationToken)), json,
            counts => Console.OutStyle.Ok($"Indexed {counts.Pages} pages and {counts.Transcripts} transcripts; vectors follow in the background.")));

    /// <summary>
    /// Send one fixed request to each configured model in config.yaml and report its latency. Needs no running service.
    /// Exit code 1 when a model is not configured, fails, or config.yaml does not load.
    /// </summary>
    /// <param name="role">Optional model role to probe: embedding or decision.</param>
    /// <param name="json">Print machine-readable JSON.</param>
    [Command("probe")]
    public Task<int> Probe([Argument] string? role = null, bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        ModelRole? only = role switch
        {
            null => null,
            _ when role.Equals("embedding", StringComparison.OrdinalIgnoreCase) => ModelRole.Embedding,
            _ when role.Equals("decision", StringComparison.OrdinalIgnoreCase) => ModelRole.Decision,
            _ => throw new UsageException($"Invalid model role '{role}'. Valid values: embedding, decision."),
        };
        var settings = SettingsLoader.Load(run.Options);
        var label = only is null ? "Probing models..." : $"Probing {ModelRoles.Name(only.Value)} model...";
        var results = await run.SpinAsync(label, json, () => ModelProbe.RunAsync(settings, only, run.Options.Time, cancellationToken));
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new ProbeReply(results), TacitApi.Json.For<ProbeReply>()));
        }
        else if (Console.OutStyle.Interactive)
        {
            Console.Out.WriteLine(FormatProbeTable(results, Console.OutStyle));
        }
        else
        {
            var style = Console.OutStyle;
            foreach (var result in results)
                Console.Out.WriteLine(ProbeLine(result, style));
        }
        return results.All(result => result.Outcome == ProbeOutcome.Succeeded) ? 0 : 1;
    });

    private static string FormatProbeTable(IReadOnlyList<ProbeResult> results, TerminalStyle style)
    {
        TableColumn[] columns = [new("ROLE"), new("MODEL"), new("STATUS")];
        var rows = new List<TableRow>(results.Count);
        foreach (var result in results)
        {
            var name = ModelRoles.Name(result.Role);
            var elapsed = result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
            var modelCell = result.Model is { Length: > 0 } model
                ? new TableCell(model)
                : new TableCell("-", style.Dim);

            if (result.Outcome == ProbeOutcome.Succeeded)
            {
                rows.Add(new TableRow([
                    TableCell.Styled($"{style.OkIcon} {style.Accent(name)}"),
                    modelCell,
                    new($"ok in {elapsed} ms", style.Green),
                ]));
                continue;
            }

            if (result.Outcome == ProbeOutcome.NotConfigured)
            {
                rows.Add(new TableRow([
                    TableCell.Styled($"{style.WarnIcon} {style.Accent(name)}"),
                    modelCell,
                    new("not configured", style.Yellow),
                ]));
                continue;
            }

            var reason = ProbeReason(result);
            var body = string.IsNullOrWhiteSpace(result.ResponseBody)
                ? null
                : $"  {style.Dim(style.Branch)} {style.Dim(result.ResponseBody.Trim().ReplaceLineEndings(" "))}";
            rows.Add(new TableRow([
                TableCell.Styled($"{style.FailIcon} {style.Accent(name)}"),
                modelCell,
                new($"failed after {elapsed} ms ({reason})", style.Red),
            ], body));
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        return text.ToString().TrimEnd();
    }

    private static string ProbeLine(ProbeResult result, TerminalStyle style)
    {
        var name = ModelRoles.Name(result.Role);
        var prefix = result.Model is { Length: > 0 } model
            ? $"{style.Accent(name)} {style.Dim($"({model})")}:"
            : $"{style.Accent(name)}:";
        var elapsed = result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
        if (result.Outcome == ProbeOutcome.Succeeded)
            return $"{prefix} {style.Green($"ok in {elapsed} ms")}";
        if (result.Outcome == ProbeOutcome.NotConfigured)
            return $"{prefix} {style.Yellow("not configured")}";
        var reason = ProbeReason(result);
        var tail = string.IsNullOrWhiteSpace(result.ResponseBody) ? "" : $": {result.ResponseBody.Trim()}";
        return $"{prefix} {style.Red($"failed after {elapsed} ms ({reason})")}{tail}";
    }

    private static string ProbeReason(ProbeResult result) => result.Failure switch
    {
        ProbeFailure.HttpStatus => $"HTTP {result.StatusCode}",
        ProbeFailure.WrongFormat => "the answer is not in the expected format",
        ProbeFailure.Timeout => "no answer in time",
        _ => "could not connect",
    };
}
