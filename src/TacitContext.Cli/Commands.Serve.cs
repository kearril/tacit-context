using System.Diagnostics;
using System.Text.Json;
using ConsoleAppFramework;
using Microsoft.Extensions.Logging;
using TacitContext.Cli.Service;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Host;

namespace TacitContext.Cli;

internal sealed partial class Commands
{
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan RestartAttemptTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RestartPollInterval = TimeSpan.FromMilliseconds(100);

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
}
