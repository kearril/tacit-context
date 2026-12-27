namespace TacitContext.Cli.Service;

internal sealed partial class ServiceManager
{
    private async Task InstallTrayAsync(string trayExecutablePath, bool noStart, CancellationToken cancellationToken)
    {
        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                await InstallTrayMacOSAsync(trayExecutablePath, noStart, cancellationToken);
                break;
            case ServicePlatform.Linux:
                system.EnsureDirectory(Path.GetDirectoryName(TrayConfigPath)!);
                var desktop = ServiceTemplates.RenderLinuxTrayDesktop(trayExecutablePath, options.TacitHome, IsCustomTacitHome);
                system.WriteAllText(TrayConfigPath, desktop, Utf8NoBom);
                break;
            case ServicePlatform.Windows:
                var command = ServiceTemplates.RenderWindowsTrayRunCommand(trayExecutablePath, options.TacitHome, IsCustomTacitHome);
                await RequireSuccessAsync(
                    "reg",
                    ["add", ServiceTemplates.WindowsRunRegistryKey, "/v", TrayServiceName, "/t", "REG_SZ", "/d", command, "/f"],
                    "Failed to register tray autostart in HKCU Run",
                    cancellationToken);
                break;
        }
    }

    private async Task InstallTrayMacOSAsync(string trayExecutablePath, bool noStart, CancellationToken cancellationToken)
    {
        var uid = system.GetUnixUid();
        var domainTarget = $"gui/{uid}/{TrayServiceName}";
        if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
            await system.RunAsync("launchctl", ["bootout", domainTarget], cancellationToken);

        WriteMacAppBundle(trayExecutablePath);
        // Refresh LaunchServices metadata so updated Info.plist (e.g. LSEnvironment) takes effect immediately.
        await system.RunAsync(
            "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister",
            ["-f", MacAppPath],
            cancellationToken);

        system.EnsureDirectory(Path.GetDirectoryName(TrayConfigPath)!);
        var plist = ServiceTemplates.RenderMacTrayLaunchdPlist(TrayServiceName, MacAppPath, options.TacitHome, IsCustomTacitHome, system.PathEnv);
        system.WriteAllText(TrayConfigPath, plist, Utf8NoBom);

        if (!noStart)
        {
            // Non-graphical SSH sessions do not have an Aqua GUI domain; keep the plist and .app bundle on disk so
            // they take effect on the next graphical login without failing installation.
            await system.RunAsync("launchctl", ["bootstrap", $"gui/{uid}", TrayConfigPath], cancellationToken);
        }
    }

    private void WriteMacAppBundle(string trayExecutablePath)
    {
        // Recreate the bundle directory so upgraded/reconfigured bundles drop stale files and get a fresh inode.
        system.DeleteDirectoryIfExists(MacAppPath);
        var contentsDir = Path.Combine(MacAppPath, "Contents");
        var macOsDir = Path.Combine(contentsDir, "MacOS");
        var resourcesDir = Path.Combine(contentsDir, "Resources");
        system.EnsureDirectory(macOsDir);
        system.EnsureDirectory(resourcesDir);

        var infoPlist = ServiceTemplates.RenderMacAppInfoPlist(TrayServiceName, MacAppName, MacAppName, options.TacitHome, IsCustomTacitHome);
        system.WriteAllText(Path.Combine(contentsDir, "Info.plist"), infoPlist, Utf8NoBom);

        // Symlink directly to the tray binary instead of wrapping it in a #!/bin/sh + exec launcher:
        // execve() increments pidversion while keeping the PID, which causes macOS MenuBarAgent to reject
        // the status item XPC connection with "process has mismatched pid version".
        var executablePath = Path.Combine(macOsDir, MacAppName);
        system.CreateSymbolicLink(executablePath, trayExecutablePath);

        system.WriteAllBytes(Path.Combine(resourcesDir, "AppIcon.icns"), ReadEmbeddedMacAppIcon());
    }

    private async Task UninstallTrayAsync(CancellationToken cancellationToken)
    {
        switch (system.Platform)
        {
            case ServicePlatform.MacOS:
                // Remove files before bootout so cleanup still completes even if bootout signals an agent process.
                system.DeleteFileIfExists(TrayConfigPath);
                system.DeleteDirectoryIfExists(MacAppPath);
                var domainTarget = $"gui/{system.GetUnixUid()}/{TrayServiceName}";
                if (await IsLaunchdLoadedAsync(domainTarget, cancellationToken))
                    await system.RunAsync("launchctl", ["bootout", domainTarget], cancellationToken);
                break;
            case ServicePlatform.Linux:
                system.DeleteFileIfExists(TrayConfigPath);
                break;
            case ServicePlatform.Windows:
                await system.RunAsync("reg", ["delete", ServiceTemplates.WindowsRunRegistryKey, "/v", TrayServiceName, "/f"], cancellationToken);
                break;
        }
    }

    private static byte[] ReadEmbeddedMacAppIcon()
    {
        using var stream = typeof(ServiceManager).Assembly.GetManifestResourceStream("TacitContext.Cli.AppIcon.icns")
            ?? throw new InvalidOperationException("Embedded AppIcon.icns resource is missing.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
