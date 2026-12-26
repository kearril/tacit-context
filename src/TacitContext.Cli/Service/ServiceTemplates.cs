using System.Security;
using System.Text;

namespace TacitContext.Cli.Service;

/// <summary>
/// Pure template rendering and stable executable path resolution for user-level OS services.
/// </summary>
internal static class ServiceTemplates
{
    public const string DefaultMacLabel = "io.tacitcontext.service";
    public const string DefaultMacTrayLabel = "io.tacitcontext.tray";
    public const string DefaultMacAppName = "TacitContext";
    public const string DefaultLinuxUnit = "tacit.service";
    public const string DefaultLinuxTrayDesktop = "tacit-tray.desktop";
    public const string DefaultWindowsTask = @"\TacitContext\Service";
    public const string DefaultWindowsTrayRunValue = "TacitContextTray";
    public const string WindowsRunRegistryKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";

    public static string TrayExecutableName(ServicePlatform platform) =>
        platform == ServicePlatform.Windows ? "tacit-tray.exe" : "tacit-tray";

    public static string TrayMacLabel(string? serviceNameOverride) =>
        string.IsNullOrWhiteSpace(serviceNameOverride) ? DefaultMacTrayLabel : $"{serviceNameOverride}.tray";

    public static string TrayMacAppName(string? serviceNameOverride) =>
        string.IsNullOrWhiteSpace(serviceNameOverride) ? DefaultMacAppName : SanitizeIdentifier(serviceNameOverride, DefaultMacAppName);

    public static string TrayWindowsRunValue(string? serviceNameOverride) =>
        string.IsNullOrWhiteSpace(serviceNameOverride) ? DefaultWindowsTrayRunValue : $"{SanitizeIdentifier(serviceNameOverride, DefaultMacAppName)}Tray";

    public static string TrayLinuxDesktopFile(string? serviceNameOverride) =>
        string.IsNullOrWhiteSpace(serviceNameOverride) ? DefaultLinuxTrayDesktop : $"{SanitizeIdentifier(serviceNameOverride, "tacit")}-tray.desktop";

    public static string SanitizeIdentifier(string raw, string fallback)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
                sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }
        var cleaned = sb.ToString().Trim('-', '.');
        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }

    /// <summary>
    /// Finds the companion `tacit-tray` executable beside `tacit` (checking the resolved symlink target directory first
    /// for Homebrew `libexec/` layouts, then the executable's own directory) and normalizes it to a stable path.
    /// </summary>
    public static string? ResolveTrayExecutablePath(string tacitExecutablePath, ServicePlatform platform, IServiceSystem system)
    {
        var trayName = TrayExecutableName(platform);
        var resolvedTarget = system.ResolveLinkTarget(tacitExecutablePath);
        if (!string.IsNullOrWhiteSpace(resolvedTarget))
        {
            var besideTarget = SiblingPath(resolvedTarget, trayName, platform);
            if (besideTarget is not null && system.FileExists(besideTarget))
                return NormalizeExecutablePath(besideTarget, platform, system);
        }

        var besideDirect = SiblingPath(tacitExecutablePath, trayName, platform);
        if (besideDirect is not null && system.FileExists(besideDirect))
            return NormalizeExecutablePath(besideDirect, platform, system);

        return null;
    }

    private static string? SiblingPath(string filePath, string siblingName, ServicePlatform platform)
    {
        if (platform == ServicePlatform.Windows)
        {
            var lastSep = filePath.LastIndexOfAny(['\\', '/']);
            return lastSep >= 0 ? $"{filePath[..(lastSep + 1)]}{siblingName}" : null;
        }
        var unixPath = filePath.Replace('\\', '/');
        var lastSlash = unixPath.LastIndexOf('/');
        return lastSlash >= 0 ? $"{unixPath[..(lastSlash + 1)]}{siblingName}" : null;
    }

    /// <summary>
    /// Resolves version-pinned Homebrew Cellar or Scoop app paths back to their stable symlink/current path so package
    /// upgrades do not break the registered service.
    /// </summary>
    public static string NormalizeExecutablePath(string processPath, ServicePlatform platform, IServiceSystem system)
    {
        if (platform == ServicePlatform.Windows)
        {
            // Match .../scoop/apps/<name>/<version>/<exe> -> .../scoop/apps/<name>/current/<exe>
            var normalized = OperatingSystem.IsWindows() ? Path.GetFullPath(processPath) : processPath.Replace('/', '\\');
            const string marker = @"\scoop\apps\";
            var idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var rest = normalized[(idx + marker.Length)..];
                var parts = rest.Split('\\', StringSplitOptions.RemoveEmptyEntries);
                // parts: [<app>, <version>, <exe>]
                if (parts.Length == 3 && !string.Equals(parts[1], "current", StringComparison.OrdinalIgnoreCase))
                {
                    var stable = normalized[..(idx + marker.Length)] + parts[0] + @"\current\" + parts[2];
                    if (system.FileExists(stable))
                        return stable;
                }
            }
            return normalized;
        }

        // Match <prefix>/Cellar/<formula>/<version>/bin/<exe> -> <prefix>/bin/<exe>
        // and <prefix>/Cellar/<formula>/<version>/libexec/<exe> -> <prefix>/opt/<formula>/libexec/<exe>
        var fullPath = OperatingSystem.IsWindows() ? processPath.Replace('\\', '/') : Path.GetFullPath(processPath);
        var unixPath = fullPath.Replace('\\', '/');
        const string cellarMarker = "/Cellar/";
        var cellarIdx = unixPath.IndexOf(cellarMarker, StringComparison.Ordinal);
        if (cellarIdx > 0)
        {
            var rest = unixPath[(cellarIdx + cellarMarker.Length)..];
            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // parts: [<formula>, <version>, "bin"|"libexec", <exe>]
            if (parts.Length == 4)
            {
                var prefix = unixPath[..cellarIdx];
                if (string.Equals(parts[2], "bin", StringComparison.Ordinal))
                {
                    var candidate = $"{prefix}/bin/{parts[3]}";
                    if (system.FileExists(candidate))
                    {
                        var target = system.ResolveLinkTarget(candidate);
                        if (target is not null && PathsEqual(target, fullPath, platform))
                            return candidate;
                    }
                }
                else if (string.Equals(parts[2], "libexec", StringComparison.Ordinal))
                {
                    var candidate = $"{prefix}/opt/{parts[0]}/libexec/{parts[3]}";
                    if (system.FileExists(candidate))
                        return candidate;
                }
            }
        }

        return fullPath;
    }

    public static bool PathsEqual(string a, string b, ServicePlatform platform)
    {
        var comparison = platform == ServicePlatform.Linux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var normA = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
        var normB = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
        return string.Equals(normA, normB, comparison);
    }

    public static string RenderLaunchdPlist(
        string label,
        string executablePath,
        string tacitHome,
        bool isCustomTacitHome,
        string? pathEnv)
    {
        var stderrLog = Path.Combine(tacitHome, "logs", "service-stderr.log");
        var env = new StringBuilder();
        AppendPlistStringEntry(env, "TACIT_SERVICE_MANAGED", "1");
        if (!string.IsNullOrWhiteSpace(pathEnv))
            AppendPlistStringEntry(env, "PATH", pathEnv);
        if (isCustomTacitHome)
            AppendPlistStringEntry(env, "TACIT_HOME", tacitHome);

        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{XmlEscape(label)}</string>
              <key>ProgramArguments</key>
              <array>
                <string>{XmlEscape(executablePath)}</string>
                <string>serve</string>
                <string>--managed</string>
              </array>
              <key>EnvironmentVariables</key>
              <dict>
            {env.ToString().TrimEnd()}
              </dict>
              <key>KeepAlive</key>
              <dict>
                <key>SuccessfulExit</key>
                <false/>
              </dict>
              <key>RunAtLoad</key>
              <true/>
              <key>StandardOutPath</key>
              <string>/dev/null</string>
              <key>StandardErrorPath</key>
              <string>{XmlEscape(stderrLog)}</string>
            </dict>
            </plist>
            """.Replace("\r\n", "\n") + "\n";
    }

    public static string RenderSystemdUnit(
        string executablePath,
        string tacitHome,
        bool isCustomTacitHome,
        string? pathEnv)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Unit]");
        sb.AppendLine("Description=TacitContext background service");
        sb.AppendLine("After=network-online.target");
        sb.AppendLine();
        sb.AppendLine("[Service]");
        sb.AppendLine("Type=simple");
        sb.AppendLine($"ExecStart={EscapeSystemdArg(executablePath)} serve --managed");
        sb.AppendLine("Restart=on-failure");
        sb.AppendLine("RestartSec=3");
        sb.AppendLine("Environment=\"TACIT_SERVICE_MANAGED=1\"");
        if (!string.IsNullOrWhiteSpace(pathEnv))
            sb.AppendLine($"Environment={EscapeSystemdEnv("PATH", pathEnv)}");
        if (isCustomTacitHome)
            sb.AppendLine($"Environment={EscapeSystemdEnv("TACIT_HOME", tacitHome)}");
        sb.AppendLine();
        sb.AppendLine("[Install]");
        sb.AppendLine("WantedBy=default.target");
        return sb.ToString().Replace("\r\n", "\n");
    }

    public static string RenderWindowsTaskXml(
        string userSid,
        string executablePath,
        string tacitHome,
        bool isCustomTacitHome)
    {
        var arguments = isCustomTacitHome
            ? $"serve --managed --home {QuoteWindowsArg(tacitHome)}"
            : "serve --managed";

        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>TacitContext background service</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{XmlEscape(userSid)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{XmlEscape(userSid)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <RestartOnFailure>
                  <Interval>PT1M</Interval>
                  <Count>999</Count>
                </RestartOnFailure>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{XmlEscape(executablePath)}</Command>
                  <Arguments>{XmlEscape(arguments)}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    public static string RenderMacTrayLaunchdPlist(
        string label,
        string macAppPath,
        string tacitHome,
        bool isCustomTacitHome,
        string? pathEnv)
    {
        var env = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(pathEnv))
            AppendPlistStringEntry(env, "PATH", pathEnv);
        if (isCustomTacitHome)
            AppendPlistStringEntry(env, "TACIT_HOME", tacitHome);

        var envBlock = env.Length == 0
            ? string.Empty
            : $"  <key>EnvironmentVariables</key>\n  <dict>\n{env.ToString().TrimEnd()}\n  </dict>\n";

        // Launch the local .app bundle via `open -g -a` so the LaunchAgent exits immediately and `tacit-tray` runs
        // under LaunchServices rather than the agent's process group (preventing `launchctl bootout` from killing
        // the tray when unchecking Start at Login).
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{XmlEscape(label)}</string>
              <key>ProgramArguments</key>
              <array>
                <string>/usr/bin/open</string>
                <string>-g</string>
                <string>-a</string>
                <string>{XmlEscape(macAppPath)}</string>
              </array>
            {envBlock}  <key>RunAtLoad</key>
              <true/>
              <key>KeepAlive</key>
              <false/>
              <key>LimitLoadToSessionType</key>
              <string>Aqua</string>
              <key>StandardOutPath</key>
              <string>/dev/null</string>
              <key>StandardErrorPath</key>
              <string>/dev/null</string>
            </dict>
            </plist>
            """.Replace("\r\n", "\n") + "\n";
    }

    public static string RenderMacAppInfoPlist(string bundleId, string displayName, string executableName) =>
        $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleIdentifier</key>
              <string>{XmlEscape(bundleId)}</string>
              <key>CFBundleName</key>
              <string>{XmlEscape(displayName)}</string>
              <key>CFBundleDisplayName</key>
              <string>{XmlEscape(displayName)}</string>
              <key>CFBundleExecutable</key>
              <string>{XmlEscape(executableName)}</string>
              <key>CFBundleIconFile</key>
              <string>AppIcon</string>
              <key>CFBundlePackageType</key>
              <string>APPL</string>
              <key>CFBundleVersion</key>
              <string>1.0</string>
              <key>CFBundleShortVersionString</key>
              <string>1.0</string>
              <key>LSUIElement</key>
              <true/>
              <key>LSRequiresNativeExecution</key>
              <true/>
              <key>LSArchitecturePriority</key>
              <array>
                <string>arm64</string>
                <string>x86_64</string>
              </array>
            </dict>
            </plist>
            """.Replace("\r\n", "\n") + "\n";

    public static string RenderMacAppLauncherScript(string trayExecutablePath, string tacitHome, bool isCustomTacitHome)
    {
        // Do not forward "$@" because LaunchServices can pass system flags such as -psn_0_xxxxx.
        var command = isCustomTacitHome
            ? $"exec {QuotePosixSingle(trayExecutablePath)} --home {QuotePosixSingle(tacitHome)}"
            : $"exec {QuotePosixSingle(trayExecutablePath)}";
        return $"#!/bin/sh\n{command}\n";
    }

    public static string RenderLinuxTrayDesktop(string trayExecutablePath, string tacitHome, bool isCustomTacitHome)
    {
        var exec = isCustomTacitHome
            ? $"{EscapeDesktopExecArg(trayExecutablePath)} --home {EscapeDesktopExecArg(tacitHome)}"
            : EscapeDesktopExecArg(trayExecutablePath);
        return $"""
            [Desktop Entry]
            Type=Application
            Name=TacitContext
            Comment=TacitContext system tray
            Exec={exec}
            Terminal=false
            X-GNOME-Autostart-enabled=true
            """.Replace("\r\n", "\n") + "\n";
    }

    public static string RenderWindowsTrayRunCommand(string trayExecutablePath, string tacitHome, bool isCustomTacitHome) =>
        isCustomTacitHome
            ? $"{QuoteWindowsArg(trayExecutablePath)} --home {QuoteWindowsArg(tacitHome)}"
            : QuoteWindowsArg(trayExecutablePath);

    private static string QuotePosixSingle(string value) =>
        $"'{value.Replace("'", "'\\''", StringComparison.Ordinal)}'";

    private static string EscapeDesktopExecArg(string value)
    {
        var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }

    private static void AppendPlistStringEntry(StringBuilder sb, string key, string value)
    {
        sb.Append("    <key>").Append(XmlEscape(key)).AppendLine("</key>");
        sb.Append("    <string>").Append(XmlEscape(value)).AppendLine("</string>");
    }

    private static string XmlEscape(string value) => SecurityElement.Escape(value) ?? string.Empty;

    private static string EscapeSystemdArg(string value)
    {
        var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }

    private static string EscapeSystemdEnv(string key, string value)
    {
        var escaped = value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("%", "%%", StringComparison.Ordinal);
        return $"\"{key}={escaped}\"";
    }

    private static string QuoteWindowsArg(string value)
    {
        // Escape embedded quotes and trailing backslashes per Windows CommandLineToArgvW rules.
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                backslashes++;
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
                backslashes = 0;
            }
            else
            {
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(c);
            }
        }
        if (backslashes > 0)
            sb.Append('\\', backslashes * 2);
        sb.Append('"');
        return sb.ToString();
    }
}
