using System.Text;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;

namespace TacitContext.Cli.Service;

internal static class ServiceOwnership
{
    public const string Managed = "managed";
    public const string External = "external";
    public const string Conflict = "conflict";
    public const string Stopped = "stopped";
}

internal sealed record ServiceStatusReply(
    string Platform,
    string ServiceName,
    string ConfigPath,
    bool ServiceManagerAvailable,
    bool Installed,
    string Ownership,
    int Port,
    int? Pid,
    bool Managed,
    string? Version,
    string? Detail);

internal sealed record ServiceActionReply(
    string Action,
    bool Ok,
    string Message,
    string? ServiceName = null,
    string? ConfigPath = null,
    string? ExecutablePath = null,
    bool? Started = null);

/// <summary>
/// Manages user-level background daemon registration and lifecycle across macOS (LaunchAgent), Linux (systemd --user),
/// and Windows (non-admin Task Scheduler XML).
/// </summary>
internal sealed class ServiceManager(TacitOptions options, IServiceSystem system)
{
    private const int PollAttempts = 35;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public string ServiceName => system.Platform switch
    {
        ServicePlatform.MacOS => options.ServiceNameOverride ?? ServiceTemplates.DefaultMacLabel,
        ServicePlatform.Linux => NormalizeLinuxUnit(options.ServiceNameOverride ?? ServiceTemplates.DefaultLinuxUnit),
        ServicePlatform.Windows => NormalizeWindowsTask(options.ServiceNameOverride ?? ServiceTemplates.DefaultWindowsTask),
        _ => ServiceTemplates.DefaultLinuxUnit,
    };

    public string ConfigPath => system.Platform switch
    {
        ServicePlatform.MacOS => Path.Combine(options.UserHome, "Library", "LaunchAgents", $"{ServiceName}.plist"),
        ServicePlatform.Linux => Path.Combine(options.UserHome, ".config", "systemd", "user", ServiceName),
        ServicePlatform.Windows => ServiceName,
        _ => ServiceName,
    };

    public string PlatformName => system.Platform switch
    {
        ServicePlatform.MacOS => "macos",
        ServicePlatform.Linux => "linux",
        ServicePlatform.Windows => "windows",
        _ => "unknown",
    };

    private bool IsCustomTacitHome =>
        !ServiceTemplates.PathsEqual(options.TacitHome, Path.Combine(options.UserHome, ".tacit"), system.Platform);

    private int ReadPort() =>
        File.Exists(SettingsLoader.PathOf(options.TacitHome))
            ? SettingsLoader.Port(options)
            : SettingsLoader.DefaultPort;

    public async Task<ServiceStatusReply> StatusAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);

        if (!managerAvailable && detail is null)
            detail = "User service manager is not available in this session; run `tacit serve` directly.";

        return new ServiceStatusReply(
            PlatformName,
            ServiceName,
            ConfigPath,
            managerAvailable,
            installed,
            ownership,
            port,
            probe.Status?.Pid,
            probe.Status?.Managed ?? false,
            probe.Status?.Version,
            detail);
    }

    public async Task<ServiceActionReply> InstallAsync(bool noStart, CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);

        if (!noStart && ownership is ServiceOwnership.External or ServiceOwnership.Conflict)
            throw new ServiceException(RefusalForOccupiedPort(port, ownership, probe.Status?.Pid, detail));

        var executablePath = ServiceTemplates.NormalizeExecutablePath(system.ExecutablePath, system.Platform, system);

        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await InstallMacOSAsync(executablePath, port, ownership, noStart, cancellationToken);
                break;
            case ServicePlatform.Linux:
                await InstallLinuxAsync(executablePath, noStart, cancellationToken);
                break;
            case ServicePlatform.Windows:
                await InstallWindowsAsync(executablePath, port, ownership, probe.Status?.Pid, noStart, cancellationToken);
                break;
        }

        var message = noStart
            ? $"Installed service '{ServiceName}' ({ConfigPath}) without starting it."
            : $"Installed and started service '{ServiceName}' ({ConfigPath}).";
        return new ServiceActionReply("install", true, message, ServiceName, ConfigPath, executablePath, !noStart);
    }

    public async Task<ServiceActionReply> UninstallAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        if (!managerAvailable)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");

        if (!installed)
            return new ServiceActionReply("uninstall", true, $"Service '{ServiceName}' is not installed.", ServiceName, ConfigPath);

        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, _) = ClassifyProbe(probe, port);

        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await UninstallMacOSAsync(port, ownership, cancellationToken);
                break;
            case ServicePlatform.Linux:
                await UninstallLinuxAsync(cancellationToken);
                break;
            case ServicePlatform.Windows:
                await UninstallWindowsAsync(port, ownership, probe.Status?.Pid, cancellationToken);
                break;
        }

        return new ServiceActionReply("uninstall", true, $"Uninstalled service '{ServiceName}'.", ServiceName, ConfigPath);
    }

    public async Task<ServiceActionReply> StartAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        if (!managerAvailable)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");
        if (!installed)
            throw new ServiceException($"Service '{ServiceName}' is not installed. Run `tacit service install` first.");

        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);
        if (ownership == ServiceOwnership.Managed)
            return new ServiceActionReply("start", true, $"Service '{ServiceName}' is already running (PID {probe.Status!.Pid}).", ServiceName, ConfigPath, Started: true);
        if (ownership is ServiceOwnership.External or ServiceOwnership.Conflict)
            throw new ServiceException(RefusalForOccupiedPort(port, ownership, probe.Status?.Pid, detail));

        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await StartMacOSAsync(cancellationToken);
                break;
            case ServicePlatform.Linux:
                await RequireSuccessAsync("systemctl", ["--user", "start", ServiceName], "Failed to start systemd user service", cancellationToken);
                break;
            case ServicePlatform.Windows:
                await RequireSuccessAsync("schtasks", ["/Run", "/TN", ServiceName], "Failed to start scheduled task", cancellationToken);
                break;
        }

        return new ServiceActionReply("start", true, $"Started service '{ServiceName}'.", ServiceName, ConfigPath, Started: true);
    }

    public async Task<ServiceActionReply> StopAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        if (!managerAvailable)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");

        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);
        if (ownership == ServiceOwnership.External)
            throw new ServiceException($"Port {port} is served by an external `tacit serve` process (PID {probe.Status!.Pid}); stop it from the terminal that started it.");
        if (ownership == ServiceOwnership.Conflict)
            throw new ServiceException(detail ?? $"Port {port} is occupied by another process; refusing to stop it.");

        if (ownership == ServiceOwnership.Stopped && !installed)
            return new ServiceActionReply("stop", true, $"Service '{ServiceName}' is already stopped.", ServiceName, ConfigPath, Started: false);

        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await StopMacOSAsync(port, ownership, cancellationToken);
                break;
            case ServicePlatform.Linux:
                if (installed)
                    await RequireSuccessAsync("systemctl", ["--user", "stop", ServiceName], "Failed to stop systemd user service", cancellationToken);
                break;
            case ServicePlatform.Windows:
                if (ownership == ServiceOwnership.Managed)
                    await StopManagedWindowsAsync(port, probe.Status!.Pid, installed, cancellationToken);
                break;
        }

        return new ServiceActionReply("stop", true, $"Stopped service '{ServiceName}'.", ServiceName, ConfigPath, Started: false);
    }

    public async Task<ServiceActionReply> RestartAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        if (!managerAvailable)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");
        if (!installed)
            throw new ServiceException($"Service '{ServiceName}' is not installed. Run `tacit service install` first.");

        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);
        if (ownership is ServiceOwnership.External or ServiceOwnership.Conflict)
            throw new ServiceException(RefusalForOccupiedPort(port, ownership, probe.Status?.Pid, detail));

        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await RestartMacOSAsync(cancellationToken);
                break;
            case ServicePlatform.Linux:
                await RequireSuccessAsync("systemctl", ["--user", "restart", ServiceName], "Failed to restart systemd user service", cancellationToken);
                break;
            case ServicePlatform.Windows:
                if (ownership == ServiceOwnership.Managed)
                {
                    await StopManagedWindowsAsync(port, probe.Status!.Pid, installed: true, cancellationToken);
                }
                else
                {
                    // When server.port changed in config.yaml, the new port reports stopped while the old task instance may still run.
                    await system.RunAsync("schtasks", ["/End", "/TN", ServiceName], cancellationToken);
                    await system.DelayAsync(PollInterval, cancellationToken);
                }
                await RequireSuccessAsync("schtasks", ["/Run", "/TN", ServiceName], "Failed to start scheduled task", cancellationToken);
                break;
        }

        return new ServiceActionReply("restart", true, $"Restarted service '{ServiceName}'.", ServiceName, ConfigPath, Started: true);
    }

    private async Task InstallMacOSAsync(string executablePath, int port, string ownership, bool noStart, CancellationToken cancellationToken)
    {
        var uid = system.GetUnixUid();
        var domainTarget = $"gui/{uid}/{ServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
        {
            await system.RunAsync("launchctl", ["bootout", domainTarget], cancellationToken);
            await WaitForLaunchdUnloadAsync(domainTarget, port, waitForPort: ownership == ServiceOwnership.Managed, cancellationToken);
        }

        system.EnsureDirectory(Path.GetDirectoryName(ConfigPath)!);
        system.EnsureDirectory(Path.Combine(options.TacitHome, "logs"));
        var plist = ServiceTemplates.RenderLaunchdPlist(ServiceName, executablePath, options.TacitHome, IsCustomTacitHome, system.PathEnv);
        system.WriteAllText(ConfigPath, plist, Utf8NoBom);

        if (!noStart)
            await RequireSuccessAsync("launchctl", ["bootstrap", $"gui/{uid}", ConfigPath], "Failed to bootstrap LaunchAgent", cancellationToken);
    }

    private async Task UninstallMacOSAsync(int port, string ownership, CancellationToken cancellationToken)
    {
        var domainTarget = $"gui/{system.GetUnixUid()}/{ServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
        {
            await system.RunAsync("launchctl", ["bootout", domainTarget], cancellationToken);
            await WaitForLaunchdUnloadAsync(domainTarget, port, waitForPort: ownership == ServiceOwnership.Managed, cancellationToken);
        }
        system.DeleteFileIfExists(ConfigPath);
    }

    private async Task StartMacOSAsync(CancellationToken cancellationToken)
    {
        var uid = system.GetUnixUid();
        var domainTarget = $"gui/{uid}/{ServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
            await RequireSuccessAsync("launchctl", ["kickstart", "-k", domainTarget], "Failed to start LaunchAgent", cancellationToken);
        else
            await RequireSuccessAsync("launchctl", ["bootstrap", $"gui/{uid}", ConfigPath], "Failed to bootstrap LaunchAgent", cancellationToken);
    }

    private async Task StopMacOSAsync(int port, string ownership, CancellationToken cancellationToken)
    {
        var domainTarget = $"gui/{system.GetUnixUid()}/{ServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
        {
            await system.RunAsync("launchctl", ["bootout", domainTarget], cancellationToken);
            await WaitForLaunchdUnloadAsync(domainTarget, port, waitForPort: ownership == ServiceOwnership.Managed, cancellationToken);
        }
    }

    private async Task RestartMacOSAsync(CancellationToken cancellationToken)
    {
        var uid = system.GetUnixUid();
        var domainTarget = $"gui/{uid}/{ServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
            await RequireSuccessAsync("launchctl", ["kickstart", "-k", domainTarget], "Failed to restart LaunchAgent", cancellationToken);
        else
            await RequireSuccessAsync("launchctl", ["bootstrap", $"gui/{uid}", ConfigPath], "Failed to bootstrap LaunchAgent", cancellationToken);
    }

    private async Task<bool> IsLaunchdLoadedAsync(string domainTarget, CancellationToken cancellationToken)
    {
        var result = await system.RunAsync("launchctl", ["print", domainTarget], cancellationToken);
        return result.ExitCode == 0;
    }

    private async Task WaitForLaunchdUnloadAsync(string domainTarget, int port, bool waitForPort, CancellationToken cancellationToken)
    {
        for (var i = 0; i < PollAttempts; i++)
        {
            var loaded = await IsLaunchdLoadedAsync(domainTarget, cancellationToken);
            var portUp = waitForPort && (await system.ProbeStatusAsync(port, cancellationToken)).Reachable;
            if (!loaded && !portUp)
                return;
            await system.DelayAsync(PollInterval, cancellationToken);
        }
    }

    private async Task InstallLinuxAsync(string executablePath, bool noStart, CancellationToken cancellationToken)
    {
        if (!await IsSystemdAvailableAsync(cancellationToken))
            throw new ServiceException("systemd user session is not available in this environment; run `tacit serve` directly.");

        system.EnsureDirectory(Path.GetDirectoryName(ConfigPath)!);
        var unit = ServiceTemplates.RenderSystemdUnit(executablePath, options.TacitHome, IsCustomTacitHome, system.PathEnv);
        system.WriteAllText(ConfigPath, unit, Utf8NoBom);

        await RequireSuccessAsync("systemctl", ["--user", "daemon-reload"], "Failed to reload systemd user daemon", cancellationToken);
        if (noStart)
        {
            await RequireSuccessAsync("systemctl", ["--user", "enable", ServiceName], "Failed to enable systemd user service", cancellationToken);
            return;
        }

        var active = await system.RunAsync("systemctl", ["--user", "is-active", "--quiet", ServiceName], cancellationToken);
        if (active.ExitCode == 0)
        {
            await RequireSuccessAsync("systemctl", ["--user", "enable", ServiceName], "Failed to enable systemd user service", cancellationToken);
            await RequireSuccessAsync("systemctl", ["--user", "restart", ServiceName], "Failed to restart systemd user service", cancellationToken);
        }
        else
        {
            await RequireSuccessAsync("systemctl", ["--user", "enable", "--now", ServiceName], "Failed to enable and start systemd user service", cancellationToken);
        }
    }

    private async Task UninstallLinuxAsync(CancellationToken cancellationToken)
    {
        await system.RunAsync("systemctl", ["--user", "disable", "--now", ServiceName], cancellationToken);
        system.DeleteFileIfExists(ConfigPath);
        await system.RunAsync("systemctl", ["--user", "daemon-reload"], cancellationToken);
    }

    private async Task InstallWindowsAsync(
        string executablePath, int port, string ownership, int? pid, bool noStart, CancellationToken cancellationToken)
    {
        if (!noStart && ownership == ServiceOwnership.Managed && pid is { } runningPid)
            await StopManagedWindowsAsync(port, runningPid, installed: true, cancellationToken);

        var xml = ServiceTemplates.RenderWindowsTaskXml(system.GetWindowsUserSid(), executablePath, options.TacitHome, IsCustomTacitHome);
        var tempXml = Path.Combine(Path.GetTempPath(), $"tacit-service-{Guid.NewGuid():N}.xml");
        try
        {
            system.WriteAllText(tempXml, xml, Encoding.Unicode);
            await RequireSuccessAsync("schtasks", ["/Create", "/XML", tempXml, "/TN", ServiceName, "/F"], "Failed to register scheduled task", cancellationToken);
        }
        finally
        {
            system.DeleteFileIfExists(tempXml);
        }

        if (!noStart)
            await RequireSuccessAsync("schtasks", ["/Run", "/TN", ServiceName], "Failed to start scheduled task", cancellationToken);
    }

    private async Task UninstallWindowsAsync(int port, string ownership, int? pid, CancellationToken cancellationToken)
    {
        if (ownership == ServiceOwnership.Managed && pid is { } runningPid)
            await StopManagedWindowsAsync(port, runningPid, installed: true, cancellationToken);
        await RequireSuccessAsync("schtasks", ["/Delete", "/TN", ServiceName, "/F"], "Failed to remove scheduled task", cancellationToken);
    }

    private async Task StopManagedWindowsAsync(int port, int verifiedPid, bool installed, CancellationToken cancellationToken)
    {
        var requested = await system.RequestShutdownAsync(port, cancellationToken);
        if (requested)
        {
            for (var i = 0; i < PollAttempts; i++)
            {
                var probe = await system.ProbeStatusAsync(port, cancellationToken);
                if (!probe.Reachable)
                    return;
                await system.DelayAsync(PollInterval, cancellationToken);
            }
        }

        // Graceful shutdown timed out or could not be delivered: end the task and terminate the verified process tree.
        if (installed)
            await system.RunAsync("schtasks", ["/End", "/TN", ServiceName], cancellationToken);
        system.TryKillProcessTree(verifiedPid);
        for (var i = 0; i < 10; i++)
        {
            if (!(await system.ProbeStatusAsync(port, cancellationToken)).Reachable)
                return;
            await system.DelayAsync(PollInterval, cancellationToken);
        }

        throw new ServiceException($"Failed to stop service '{ServiceName}' (PID {verifiedPid}) on port {port}.");
    }

    private async Task<(bool ManagerAvailable, bool Installed)> QueryServiceRegistrationAsync(CancellationToken cancellationToken)
    {
        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                return (true, system.FileExists(ConfigPath));
            case ServicePlatform.Linux:
                var available = await IsSystemdAvailableAsync(cancellationToken);
                return (available, system.FileExists(ConfigPath));
            case ServicePlatform.Windows:
                var query = await system.RunAsync("schtasks", ["/Query", "/TN", ServiceName], cancellationToken);
                return (true, query.ExitCode == 0);
            default:
                return (false, false);
        }
    }

    private async Task<bool> IsSystemdAvailableAsync(CancellationToken cancellationToken)
    {
        var result = await system.RunAsync("systemctl", ["--user", "show-environment"], cancellationToken);
        return result.ExitCode == 0;
    }

    private async Task RequireSuccessAsync(string fileName, IReadOnlyList<string> arguments, string failurePrefix, CancellationToken cancellationToken)
    {
        var result = await system.RunAsync(fileName, arguments, cancellationToken);
        if (result.ExitCode == 0)
            return;
        var detail = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut.Trim() : result.StdErr.Trim();
        var suffix = string.IsNullOrEmpty(detail) ? $"exit code {result.ExitCode}" : detail;
        throw new ServiceException($"{failurePrefix}: {suffix}");
    }

    private (string Ownership, string? Detail) ClassifyProbe(PortProbeResult probe, int port)
    {
        if (!probe.Reachable)
            return (ServiceOwnership.Stopped, null);
        if (probe.NonTacitResponse || probe.Status is null)
            return (ServiceOwnership.Conflict, probe.Detail ?? $"Port {port} is in use by another program.");
        if (!ServiceTemplates.PathsEqual(probe.Status.Files.Home, options.TacitHome, system.Platform))
            return (ServiceOwnership.Conflict, $"Port {port} is in use by another TacitContext instance ({probe.Status.Files.Home}).");
        return probe.Status.Managed
            ? (ServiceOwnership.Managed, null)
            : (ServiceOwnership.External, $"Port {port} is served by a foreground `tacit serve` process (PID {probe.Status.Pid}).");
    }

    private static string RefusalForOccupiedPort(int port, string ownership, int? pid, string? detail) =>
        ownership == ServiceOwnership.External
            ? $"Port {port} is already in use by an external `tacit serve` process (PID {pid}). Stop it before starting the managed service."
            : detail ?? $"Port {port} is already in use by another program.";

    private static string NormalizeLinuxUnit(string name) =>
        name.EndsWith(".service", StringComparison.Ordinal) ? name : $"{name}.service";

    private static string NormalizeWindowsTask(string name) =>
        name.StartsWith('\\') ? name : $@"\{name}";
}
