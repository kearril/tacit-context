using System.Text;

namespace TacitContext.Cli.Service;

internal sealed partial class ServiceManager
{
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
}
