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
    string? Detail,
    bool TrayInstalled = false,
    string? TrayConfigPath = null);

internal sealed record ServiceActionReply(
    string Action,
    bool Ok,
    string Message,
    string? ServiceName = null,
    string? ConfigPath = null,
    string? ExecutablePath = null,
    bool? Started = null,
    bool? TrayInstalled = null);

/// <summary>
/// Manages user-level background daemon registration and lifecycle across macOS (LaunchAgent), Linux (systemd --user),
/// and Windows (non-admin Task Scheduler XML).
/// </summary>
internal sealed partial class ServiceManager(TacitOptions options, IServiceSystem system)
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

    public string TrayServiceName => system.Platform switch
    {
        ServicePlatform.MacOS => ServiceTemplates.TrayMacLabel(options.ServiceNameOverride),
        ServicePlatform.Linux => ServiceTemplates.TrayLinuxDesktopFile(options.ServiceNameOverride),
        ServicePlatform.Windows => ServiceTemplates.TrayWindowsRunValue(options.ServiceNameOverride),
        _ => ServiceTemplates.DefaultLinuxTrayDesktop,
    };

    public string TrayConfigPath => system.Platform switch
    {
        ServicePlatform.MacOS => Path.Combine(options.UserHome, "Library", "LaunchAgents", $"{TrayServiceName}.plist"),
        ServicePlatform.Linux => Path.Combine(ResolveXdgConfigHome(), "autostart", TrayServiceName),
        ServicePlatform.Windows => $@"{ServiceTemplates.WindowsRunRegistryKey}\{TrayServiceName}",
        _ => TrayServiceName,
    };

    private string ResolveXdgConfigHome()
    {
        var xdg = system.XdgConfigHome;
        return string.IsNullOrWhiteSpace(xdg) ? Path.Combine(options.UserHome, ".config") : xdg;
    }

    public string MacAppName => ServiceTemplates.TrayMacAppName(options.ServiceNameOverride);

    public string MacAppPath => Path.Combine(options.UserHome, "Applications", $"{MacAppName}.app");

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
        var trayInstalled = await QueryTrayRegistrationAsync(cancellationToken);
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
            detail,
            trayInstalled,
            TrayConfigPath);
    }

    public async Task<ServiceActionReply> InstallAsync(bool noStart, bool withTray, CancellationToken cancellationToken)
    {
        if (withTray)
        {
            var trayExecutablePath = ServiceTemplates.ResolveTrayExecutablePath(system.ExecutablePath, system.Platform, system)
                ?? throw new ServiceException(
                    $"Could not find '{ServiceTemplates.TrayExecutableName(system.Platform)}' beside '{system.ExecutablePath}'.");

            var trayInitialized = false;
            if (!File.Exists(SettingsLoader.PathOf(options.TacitHome)))
            {
                await TacitInit.RunAsync(options, new InitTargets(), cancellationToken);
                trayInitialized = true;
            }

            await InstallTrayAsync(trayExecutablePath, noStart, cancellationToken);

            // macOS launches the tray via LaunchAgent bootstrap inside InstallTrayMacOSAsync; Windows and Linux launch
            // detached directly here (best effort so headless/SSH sessions still succeed writing the autostart entry).
            if (!noStart && system.Platform != ServicePlatform.MacOS)
                system.StartDetached(trayExecutablePath, BuildTrayLaunchArgs(noAutostart: false));

            var trayMessage = noStart
                ? $"Installed tray autostart '{TrayServiceName}' ({TrayConfigPath}) without starting it."
                : $"Installed tray autostart '{TrayServiceName}' ({TrayConfigPath}).";
            if (trayInitialized)
                trayMessage = $"Initialized {options.TacitHome}. {trayMessage}";
            return new ServiceActionReply("install", true, trayMessage, TrayServiceName, TrayConfigPath, trayExecutablePath, !noStart, TrayInstalled: true);
        }

        var port = ReadPort();
        var (managerAvailable, _) = await QueryServiceRegistrationAsync(cancellationToken);
        var trayAlreadyInstalled = await QueryTrayRegistrationAsync(cancellationToken);
        var probe = await system.ProbeStatusAsync(port, cancellationToken);
        var (ownership, detail) = ClassifyProbe(probe, port);

        if (!managerAvailable)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");

        if (!noStart && ownership is ServiceOwnership.External or ServiceOwnership.Conflict)
            throw new ServiceException(RefusalForOccupiedPort(port, ownership, probe.Status?.Pid, detail));

        var initialized = false;
        if (!File.Exists(SettingsLoader.PathOf(options.TacitHome)))
        {
            await TacitInit.RunAsync(options, new InitTargets(), cancellationToken);
            initialized = true;
        }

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
        if (initialized)
            message = $"Initialized {options.TacitHome}. {message}";
        return new ServiceActionReply("install", true, message, ServiceName, ConfigPath, executablePath, !noStart, trayAlreadyInstalled);
    }

    public async Task<ServiceActionReply> UninstallAsync(CancellationToken cancellationToken)
    {
        var port = ReadPort();
        var (managerAvailable, installed) = await QueryServiceRegistrationAsync(cancellationToken);
        var hasTrayEntry = await HasTrayRegistrationEntryAsync(cancellationToken);
        if (!managerAvailable && !hasTrayEntry)
            throw new ServiceException("User service manager is not available in this session; run `tacit serve` directly.");

        if (!installed && !hasTrayEntry)
            return new ServiceActionReply("uninstall", true, $"Service '{ServiceName}' is not installed.", ServiceName, ConfigPath, TrayInstalled: false);

        if (installed)
        {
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
        }

        await UninstallTrayAsync(cancellationToken);

        return new ServiceActionReply("uninstall", true, $"Uninstalled service '{ServiceName}'.", ServiceName, ConfigPath, TrayInstalled: false);
    }

    public ServiceActionReply LaunchTray(bool noAutostart)
    {
        var trayExecutablePath = ServiceTemplates.ResolveTrayExecutablePath(system.ExecutablePath, system.Platform, system)
            ?? throw new ServiceException(
                $"Could not find '{ServiceTemplates.TrayExecutableName(system.Platform)}' beside '{system.ExecutablePath}'.");

        var args = BuildTrayLaunchArgs(noAutostart);

        if (!system.StartDetached(trayExecutablePath, args))
            throw new ServiceException($"Failed to launch '{trayExecutablePath}'.");

        return new ServiceActionReply("tray", true, $"Launched '{trayExecutablePath}'.", ExecutablePath: trayExecutablePath, Started: true);
    }

    private List<string> BuildTrayLaunchArgs(bool noAutostart)
    {
        var args = new List<string>();
        if (IsCustomTacitHome)
        {
            args.Add("--home");
            args.Add(options.TacitHome);
        }
        if (noAutostart)
            args.Add("--no-autostart");
        return args;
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


    private async Task<bool> HasTrayRegistrationEntryAsync(CancellationToken cancellationToken)
    {
        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                return system.FileExists(TrayConfigPath) || system.DirectoryExists(MacAppPath);
            case ServicePlatform.Linux:
                return system.FileExists(TrayConfigPath);
            case ServicePlatform.Windows:
                var query = await system.RunAsync("reg", ["query", ServiceTemplates.WindowsRunRegistryKey, "/v", TrayServiceName], cancellationToken);
                return query.ExitCode == 0;
            default:
                return false;
        }
    }

    private async Task<bool> QueryTrayRegistrationAsync(CancellationToken cancellationToken)
    {
        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                return system.FileExists(TrayConfigPath);
            case ServicePlatform.Linux:
                return system.FileExists(TrayConfigPath) && !IsDesktopEntryHidden(TrayConfigPath);
            case ServicePlatform.Windows:
                var query = await system.RunAsync("reg", ["query", ServiceTemplates.WindowsRunRegistryKey, "/v", TrayServiceName], cancellationToken);
                if (query.ExitCode != 0)
                    return false;
                var exe = ParseWindowsRunExecutable(query.StdOut, TrayServiceName);
                return exe is not null && system.FileExists(exe);
            default:
                return false;
        }
    }

    private bool IsDesktopEntryHidden(string path)
    {
        var content = system.ReadAllText(path);
        if (content is null)
            return false;
        return content.Split('\n').Any(line =>
            string.Equals(line.Trim(), "Hidden=true", StringComparison.OrdinalIgnoreCase));
    }

    internal static string? ParseWindowsRunExecutable(string regQueryOutput, string valueName)
    {
        foreach (var rawLine in regQueryOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith(valueName, StringComparison.OrdinalIgnoreCase))
                continue;
            var markerIdx = line.IndexOf("REG_SZ", StringComparison.OrdinalIgnoreCase);
            if (markerIdx < 0)
                continue;
            var cmd = line[(markerIdx + "REG_SZ".Length)..].Trim();
            if (string.IsNullOrEmpty(cmd))
                return null;
            if (cmd[0] == '"')
            {
                var end = cmd.IndexOf('"', 1);
                return end > 1 ? cmd[1..end] : null;
            }
            var space = cmd.IndexOf(' ');
            return space > 0 ? cmd[..space] : cmd;
        }
        return null;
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
