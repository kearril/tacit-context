using System.Security;
using System.Text;

namespace TacitContext.Cli.Service;

/// <summary>
/// Pure template rendering and stable executable path resolution for user-level OS services.
/// </summary>
internal static class ServiceTemplates
{
    public const string DefaultMacLabel = "io.tacitcontext.service";
    public const string DefaultLinuxUnit = "tacit.service";
    public const string DefaultWindowsTask = @"\TacitContext\Service";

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
        var fullPath = Path.GetFullPath(processPath);
        var unixPath = fullPath.Replace('\\', '/');
        const string cellarMarker = "/Cellar/";
        var cellarIdx = unixPath.IndexOf(cellarMarker, StringComparison.Ordinal);
        if (cellarIdx > 0)
        {
            var rest = unixPath[(cellarIdx + cellarMarker.Length)..];
            var parts = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // parts: [<formula>, <version>, "bin", <exe>]
            if (parts.Length == 4 && string.Equals(parts[2], "bin", StringComparison.Ordinal))
            {
                var prefix = unixPath[..cellarIdx];
                var candidate = $"{prefix}/bin/{parts[3]}";
                if (system.FileExists(candidate))
                {
                    var target = system.ResolveLinkTarget(candidate);
                    if (target is not null && PathsEqual(target, fullPath, platform))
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
