using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using TacitContext.Cli.Service;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Tests;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class ServiceCommandTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void NormalizeExecutablePath_resolves_homebrew_and_scoop_to_stable_paths()
    {
        var macSys = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/Cellar/tacit/2.5.0/bin/tacit",
        };
        macSys.ExistingFiles.Add("/opt/homebrew/bin/tacit");
        macSys.Symlinks["/opt/homebrew/bin/tacit"] = "/opt/homebrew/Cellar/tacit/2.5.0/bin/tacit";

        Assert.Equal(
            "/opt/homebrew/bin/tacit",
            ServiceTemplates.NormalizeExecutablePath(macSys.ExecutablePath, ServicePlatform.MacOS, macSys));

        var linuxBrew = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/home/linuxbrew/.linuxbrew/Cellar/tacit/2.5.0/bin/tacit",
        };
        linuxBrew.ExistingFiles.Add("/home/linuxbrew/.linuxbrew/bin/tacit");
        linuxBrew.Symlinks["/home/linuxbrew/.linuxbrew/bin/tacit"] = "/home/linuxbrew/.linuxbrew/Cellar/tacit/2.5.0/bin/tacit";

        Assert.Equal(
            "/home/linuxbrew/.linuxbrew/bin/tacit",
            ServiceTemplates.NormalizeExecutablePath(linuxBrew.ExecutablePath, ServicePlatform.Linux, linuxBrew));

        var winSys = new FakeServiceSystem(ServicePlatform.Windows)
        {
            ExecutablePath = @"C:\Users\dev\scoop\apps\tacit\2.5.0\tacit.exe",
        };
        winSys.ExistingFiles.Add(@"C:\Users\dev\scoop\apps\tacit\current\tacit.exe");

        Assert.Equal(
            @"C:\Users\dev\scoop\apps\tacit\current\tacit.exe",
            ServiceTemplates.NormalizeExecutablePath(winSys.ExecutablePath, ServicePlatform.Windows, winSys));

        // Homebrew libexec layout resolves to <prefix>/opt/<formula>/libexec/<exe>
        var macLibexec = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/Cellar/tacit/2.5.0/libexec/tacit",
        };
        macLibexec.ExistingFiles.Add("/opt/homebrew/opt/tacit/libexec/tacit");
        macLibexec.ExistingFiles.Add("/opt/homebrew/Cellar/tacit/2.5.0/libexec/tacit-tray");
        macLibexec.ExistingFiles.Add("/opt/homebrew/opt/tacit/libexec/tacit-tray");
        macLibexec.Symlinks["/opt/homebrew/bin/tacit"] = "/opt/homebrew/Cellar/tacit/2.5.0/libexec/tacit";

        Assert.Equal(
            "/opt/homebrew/opt/tacit/libexec/tacit",
            ServiceTemplates.NormalizeExecutablePath(macLibexec.ExecutablePath, ServicePlatform.MacOS, macLibexec));
        Assert.Equal(
            "/opt/homebrew/opt/tacit/libexec/tacit-tray",
            ServiceTemplates.ResolveTrayExecutablePath("/opt/homebrew/bin/tacit", ServicePlatform.MacOS, macLibexec));
    }

    [Fact]
    public void Templates_render_mac_linux_and_windows_configs_with_security_and_escaping_guarantees()
    {
        var plist = ServiceTemplates.RenderLaunchdPlist(
            "io.tacitcontext.service",
            "/opt/homebrew/bin/tacit",
            "/tmp/custom & home",
            isCustomTacitHome: true,
            pathEnv: "/opt/homebrew/bin:/usr/bin:/bin");

        Assert.Contains("<key>SuccessfulExit</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<false/>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>RunAtLoad</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<string>/dev/null</string>", plist, StringComparison.Ordinal);
        Assert.Contains("service-stderr.log", plist, StringComparison.Ordinal);
        Assert.Contains("<key>TACIT_SERVICE_MANAGED</key>", plist, StringComparison.Ordinal);
        Assert.Contains("<key>PATH</key>", plist, StringComparison.Ordinal);
        Assert.Contains("/tmp/custom &amp; home", plist, StringComparison.Ordinal);
        Assert.DoesNotContain("TACIT_EMBEDDING_API_KEY", plist, StringComparison.Ordinal);
        Assert.DoesNotContain("TACIT_DECISION_API_KEY", plist, StringComparison.Ordinal);

        var unit = ServiceTemplates.RenderSystemdUnit(
            "/opt/my%app/bin/tacit",
            "/home/dev/100%tacit",
            isCustomTacitHome: true,
            pathEnv: "/usr/local/bin:/usr/bin");

        Assert.Contains("Restart=on-failure", unit, StringComparison.Ordinal);
        Assert.Contains("ExecStart=\"/opt/my%%app/bin/tacit\" serve --managed", unit, StringComparison.Ordinal);
        Assert.Contains("Environment=\"TACIT_SERVICE_MANAGED=1\"", unit, StringComparison.Ordinal);
        Assert.Contains("Environment=\"TACIT_HOME=/home/dev/100%%tacit\"", unit, StringComparison.Ordinal);
        Assert.DoesNotContain("TACIT_EMBEDDING_API_KEY", unit, StringComparison.Ordinal);

        var xml = ServiceTemplates.RenderWindowsTaskXml(
            "S-1-5-21-1000-2000-3000-1001",
            @"C:\Users\dev\scoop\apps\tacit\current\tacit.exe",
            @"C:\Users\dev\my tacit home",
            isCustomTacitHome: true);

        Assert.Contains("encoding=\"UTF-16\"", xml, StringComparison.Ordinal);
        Assert.Contains("<UserId>S-1-5-21-1000-2000-3000-1001</UserId>", xml, StringComparison.Ordinal);
        Assert.Contains("<LogonType>InteractiveToken</LogonType>", xml, StringComparison.Ordinal);
        Assert.Contains("<RunLevel>LeastPrivilege</RunLevel>", xml, StringComparison.Ordinal);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml, StringComparison.Ordinal);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml, StringComparison.Ordinal);
        Assert.Contains("<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>", xml, StringComparison.Ordinal);
        Assert.Contains("<MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>", xml, StringComparison.Ordinal);
        Assert.Contains("<Interval>PT1M</Interval>", xml, StringComparison.Ordinal);
        Assert.Contains("<Command>C:\\Users\\dev\\scoop\\apps\\tacit\\current\\tacit.exe</Command>", xml, StringComparison.Ordinal);
        Assert.Contains("serve --managed --home &quot;C:\\Users\\dev\\my tacit home&quot;", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("conhost", xml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("wscript", xml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MacOS_install_no_start_start_bootout_and_uninstall_follow_launchctl_state_machine()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/bin/tacit",
            PathEnv = "/opt/homebrew/bin:/usr/bin:/bin",
        };
        var opts = OptionsFor(_home);

        // install --no-start writes plist without calling launchctl bootstrap.
        var installNoStart = await RunServiceAsync(opts, sys, "service", "install", "--no-start", "--json");
        Assert.Equal(0, installNoStart.ExitCode);
        var installJson = JsonNode.Parse(installNoStart.Stdout)!;
        Assert.False(installJson["started"]!.GetValue<bool>());
        Assert.DoesNotContain(sys.Commands, cmd => cmd.StartsWith("launchctl bootstrap", StringComparison.Ordinal));
        var plistPath = Path.Combine(_home.UserHome, "Library", "LaunchAgents", "io.tacitcontext.service.plist");
        Assert.True(sys.WrittenFiles.ContainsKey(plistPath));

        // start when unloaded calls bootstrap.
        sys.Commands.Clear();
        var startUnloaded = await RunServiceAsync(opts, sys, "service", "start");
        Assert.Equal(0, startUnloaded.ExitCode);
        Assert.Contains(sys.Commands, cmd => cmd.StartsWith("launchctl bootstrap gui/501 ", StringComparison.Ordinal));

        // start when already loaded (stopped on port) calls kickstart -k.
        sys.Commands.Clear();
        sys.LaunchdLoaded = true;
        var startLoaded = await RunServiceAsync(opts, sys, "service", "start");
        Assert.Equal(0, startLoaded.ExitCode);
        Assert.Contains("launchctl kickstart -k gui/501/io.tacitcontext.service", sys.Commands);

        // Re-running install when loaded performs bootout -> wait -> write -> bootstrap.
        sys.Commands.Clear();
        sys.LaunchdLoaded = true;
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 4242, managed: true), false, null);
        var reinstall = await RunServiceAsync(opts, sys, "service", "install");
        Assert.Equal(0, reinstall.ExitCode);
        var bootoutIdx = sys.Commands.IndexOf("launchctl bootout gui/501/io.tacitcontext.service");
        var bootstrapIdx = sys.Commands.FindIndex(c => c.StartsWith("launchctl bootstrap gui/501 ", StringComparison.Ordinal));
        Assert.True(bootoutIdx >= 0 && bootstrapIdx > bootoutIdx);

        // uninstall removes plist and is idempotent when called a second time.
        var uninstall1 = await RunServiceAsync(opts, sys, "service", "uninstall");
        Assert.Equal(0, uninstall1.ExitCode);
        Assert.False(sys.FileExists(plistPath));
        var uninstall2 = await RunServiceAsync(opts, sys, "service", "uninstall");
        Assert.Equal(0, uninstall2.ExitCode);
    }

    [Fact]
    public async Task Linux_install_refreshes_active_unit_and_degrades_cleanly_without_systemd()
    {
        var sys = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/usr/local/bin/tacit",
            SystemdAvailable = true,
            SystemdActive = true,
        };
        var opts = OptionsFor(_home);

        // Active unit re-install runs daemon-reload + enable + restart.
        var activeReinstall = await RunServiceAsync(opts, sys, "service", "install");
        Assert.Equal(0, activeReinstall.ExitCode);
        Assert.Contains("systemctl --user daemon-reload", sys.Commands);
        Assert.Contains("systemctl --user enable tacit.service", sys.Commands);
        Assert.Contains("systemctl --user restart tacit.service", sys.Commands);

        // Inactive unit install runs enable --now.
        sys.Commands.Clear();
        sys.SystemdActive = false;
        var freshInstall = await RunServiceAsync(opts, sys, "service", "install");
        Assert.Equal(0, freshInstall.ExitCode);
        Assert.Contains("systemctl --user enable --now tacit.service", sys.Commands);

        // Without systemd user session, change commands fail with exit 1 while status succeeds with serviceManagerAvailable=false.
        sys.SystemdAvailable = false;
        var failInstall = await RunServiceAsync(opts, sys, "service", "install");
        Assert.Equal(1, failInstall.ExitCode);
        Assert.Contains("tacit serve", failInstall.Stderr, StringComparison.Ordinal);

        var statusWithoutSystemd = await RunServiceAsync(opts, sys, "service", "status", "--json");
        Assert.Equal(0, statusWithoutSystemd.ExitCode);
        var statusJson = JsonNode.Parse(statusWithoutSystemd.Stdout)!;
        Assert.False(statusJson["serviceManagerAvailable"]!.GetValue<bool>());
        Assert.Equal("stopped", statusJson["ownership"]!.GetValue<string>());
    }

    [Fact]
    public async Task Windows_stop_checks_ownership_uses_graceful_shutdown_and_falls_back_on_timeout()
    {
        var sys = new FakeServiceSystem(ServicePlatform.Windows)
        {
            ExecutablePath = @"C:\Users\dev\scoop\apps\tacit\current\tacit.exe",
            WindowsTaskExists = true,
        };
        var opts = OptionsFor(_home);

        // External process on the port: stop refuses without calling shutdown.
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 5001, managed: false), false, null);
        var stopExternal = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(1, stopExternal.ExitCode);
        Assert.Equal(0, sys.ShutdownCalls);

        // Conflict (different TACIT_HOME): stop refuses without calling shutdown.
        sys.Probe = new PortProbeResult(true, FakeStatus(Path.Combine(_home.UserHome, "other-home"), pid: 5002, managed: true), false, null);
        var stopOtherHome = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(1, stopOtherHome.ExitCode);
        Assert.Equal(0, sys.ShutdownCalls);

        // Managed process on same TACIT_HOME: graceful /api/shutdown succeeds without killing.
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 5003, managed: true), false, null);
        sys.ShutdownStopsPort = true;
        var stopGraceful = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(0, stopGraceful.ExitCode);
        Assert.Equal(1, sys.ShutdownCalls);
        Assert.Empty(sys.KilledPids);

        // Managed process that ignores shutdown: falls back to schtasks /End + KillProcessTree(pid).
        sys.Commands.Clear();
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 5004, managed: true), false, null);
        sys.ShutdownStopsPort = false;
        var stopFallback = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(0, stopFallback.ExitCode);
        Assert.Contains(@"schtasks /End /TN \TacitContext\Service", sys.Commands);
        Assert.Contains(5004, sys.KilledPids);

        // If the port still stays reachable after fallback termination, stop fails with exit 1 instead of silently succeeding.
        sys.Commands.Clear();
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 5005, managed: true), false, null);
        sys.KillStopsPort = false;
        var stopStuck = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(1, stopStuck.ExitCode);
        Assert.Contains("Failed to stop service", stopStuck.Stderr, StringComparison.Ordinal);
        sys.KillStopsPort = true;
    }

    [Fact]
    public async Task Windows_install_cleans_temp_xml_and_restart_ends_old_task_after_port_change()
    {
        var sys = new FakeServiceSystem(ServicePlatform.Windows)
        {
            ExecutablePath = @"C:\Users\dev\scoop\apps\tacit\current\tacit.exe",
        };
        var opts = OptionsFor(_home);

        var install = await RunServiceAsync(opts, sys, "service", "install", "--json");
        Assert.Equal(0, install.ExitCode);
        Assert.Contains(sys.Commands, c => c.StartsWith("schtasks /Create /XML ", StringComparison.Ordinal) && c.Contains(@"/TN \TacitContext\Service /F", StringComparison.Ordinal));
        Assert.Contains(@"schtasks /Run /TN \TacitContext\Service", sys.Commands);
        Assert.Empty(sys.WrittenFiles); // Temp XML removed in finally.

        // Port changed so new port probes as stopped: restart still calls schtasks /End before /Run so IgnoreNew does not skip it.
        sys.Commands.Clear();
        sys.Probe = new PortProbeResult(false, null, false, null);
        var restart = await RunServiceAsync(opts, sys, "service", "restart", "--json");
        Assert.Equal(0, restart.ExitCode);
        var endIdx = sys.Commands.IndexOf(@"schtasks /End /TN \TacitContext\Service");
        var runIdx = sys.Commands.IndexOf(@"schtasks /Run /TN \TacitContext\Service");
        Assert.True(endIdx >= 0 && runIdx > endIdx);
    }

    [Fact]
    public async Task Restart_and_idempotent_start_stop_enforce_preconditions()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS);
        var opts = OptionsFor(_home);

        // Uninstalled restart fails with exit 1.
        var restartMissing = await RunServiceAsync(opts, sys, "service", "restart");
        Assert.Equal(1, restartMissing.ExitCode);
        Assert.Contains("tacit service install", restartMissing.Stderr, StringComparison.Ordinal);

        // Stopped stop is idempotent (exit 0).
        var stopIdle = await RunServiceAsync(opts, sys, "service", "stop");
        Assert.Equal(0, stopIdle.ExitCode);

        // Installed + already running managed start is idempotent (exit 0 without calling launchctl kickstart/bootstrap).
        var install = await RunServiceAsync(opts, sys, "service", "install", "--no-start");
        Assert.Equal(0, install.ExitCode);
        sys.Commands.Clear();
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 777, managed: true), false, null);
        var startIdempotent = await RunServiceAsync(opts, sys, "service", "start");
        Assert.Equal(0, startIdempotent.ExitCode);
        Assert.DoesNotContain(sys.Commands, c => c.Contains("bootstrap", StringComparison.Ordinal) || c.Contains("kickstart", StringComparison.Ordinal));

        // Conflict blocks restart with exit 1.
        sys.Probe = new PortProbeResult(true, null, true, "Port 18888 occupied");
        var restartConflict = await RunServiceAsync(opts, sys, "service", "restart");
        Assert.Equal(1, restartConflict.ExitCode);
    }

    [Fact]
    public async Task Status_reports_all_four_ownership_states_and_uninstalled_start_fails_cleanly()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS);
        var opts = OptionsFor(_home);

        // Uninstalled start / restart fail with exit 1.
        var startMissing = await RunServiceAsync(opts, sys, "service", "start");
        Assert.Equal(1, startMissing.ExitCode);
        Assert.Contains("tacit service install", startMissing.Stderr, StringComparison.Ordinal);

        // 1. stopped
        Assert.Equal("stopped", await ReadOwnershipAsync(opts, sys));

        // 2. managed
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 101, managed: true), false, null);
        Assert.Equal("managed", await ReadOwnershipAsync(opts, sys));

        // 3. external
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 102, managed: false), false, null);
        Assert.Equal("external", await ReadOwnershipAsync(opts, sys));

        // 4a. conflict (different TACIT_HOME)
        sys.Probe = new PortProbeResult(true, FakeStatus(Path.Combine(_home.UserHome, "other"), pid: 103, managed: true), false, null);
        Assert.Equal("conflict", await ReadOwnershipAsync(opts, sys));

        // 4b. conflict (non-tacit process)
        sys.Probe = new PortProbeResult(true, null, true, "Port 18888 answered with HTTP 404, not as tacit serve.");
        Assert.Equal("conflict", await ReadOwnershipAsync(opts, sys));
    }

    [Fact]
    public async Task Install_auto_initializes_missing_home_and_skips_on_precondition_failure()
    {
        var opts = OptionsFor(_home);
        var configPath = Path.Combine(_home.TacitHome, "config.yaml");
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");

        // Unavailable service manager must fail before creating config or repositories.
        var unavailable = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/usr/local/bin/tacit",
            SystemdAvailable = false,
        };
        var refused = await RunServiceAsync(opts, unavailable, "service", "install");
        Assert.Equal(1, refused.ExitCode);
        Assert.False(File.Exists(configPath));
        Assert.False(Directory.Exists(contextDir));
        Assert.False(Directory.Exists(rawDir));
        Assert.Empty(unavailable.WrittenFiles);

        // Occupied port must fail before creating config or repositories.
        var occupied = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/bin/tacit",
            Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 7001, managed: false), false, null),
        };
        var portConflict = await RunServiceAsync(opts, occupied, "service", "install");
        Assert.Equal(1, portConflict.ExitCode);
        Assert.False(File.Exists(configPath));
        Assert.False(Directory.Exists(contextDir));
        Assert.False(Directory.Exists(rawDir));
        Assert.Empty(occupied.WrittenFiles);

        // Non-empty non-git context/ must abort before writing any OS service config.
        Directory.CreateDirectory(contextDir);
        File.WriteAllText(Path.Combine(contextDir, "stray.txt"), "keep");
        var blockedSys = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/usr/local/bin/tacit",
            SystemdAvailable = true,
            SystemdActive = false,
        };
        var nonEmpty = await RunServiceAsync(opts, blockedSys, "service", "install", "--no-start");
        Assert.Equal(1, nonEmpty.ExitCode);
        Assert.False(File.Exists(configPath));
        Assert.Empty(blockedSys.WrittenFiles);
        Directory.Delete(contextDir, recursive: true);

        // First install initializes config.yaml, context/, and raw/.
        var sys = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/usr/local/bin/tacit",
            SystemdAvailable = true,
            SystemdActive = false,
        };
        var first = await RunServiceAsync(opts, sys, "service", "install", "--no-start");
        Assert.Equal(0, first.ExitCode);
        Assert.Contains("Initialized ", first.Stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(configPath));
        Assert.True(Directory.Exists(Path.Combine(contextDir, ".git")));
        Assert.True(Directory.Exists(Path.Combine(rawDir, ".git")));

        // Re-running install preserves an existing config.yaml untouched.
        var customConfig = "machine:\n  name: kept-machine\n";
        File.WriteAllText(configPath, customConfig);
        var second = await RunServiceAsync(opts, sys, "service", "install", "--no-start");
        Assert.Equal(0, second.ExitCode);
        Assert.DoesNotContain("Initialized ", second.Stdout, StringComparison.Ordinal);
        Assert.Equal(customConfig, File.ReadAllText(configPath));
    }

    [Fact]
    public async Task Serve_managed_exits_cleanly_with_code_0_on_loopback_shutdown()
    {
        var port = CliHarness.FreePort();
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(contextDir);
        Directory.CreateDirectory(rawDir);
        TestHome.Git(contextDir, "init", "-q", "-b", "main");
        TestHome.Git(rawDir, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(_home.TacitHome, "config.yaml"), $"""
            server:
              port: {port}
            machine:
              name: workstation
            """);

        var opts = OptionsFor(_home);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        // Exercise --home override and ServiceManaged from options (TACIT_SERVICE_MANAGED=1 path).
        var customHomeOpts = opts with { TacitHome = Path.Combine(_home.UserHome, "unused-default"), ServiceManaged = true };
        var serveTask = CommandLine.RunAsync(["serve", "--home", _home.TacitHome], customHomeOpts, new CliConsole(stdout, stderr), cts.Token);

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/api/") };
        TacitStatus? status = null;
        for (var i = 0; i < 60 && status is null; i++)
        {
            await Task.Delay(100, cts.Token);
            try
            {
                var body = await http.GetStringAsync("status", cts.Token);
                status = ServiceClient.Parse<TacitStatus>(body);
            }
            catch (HttpRequestException)
            {
            }
        }

        Assert.NotNull(status);
        Assert.True(status!.Managed);
        Assert.Equal(Environment.ProcessId, status.Pid);

        using var shutdownContent = new StringContent("{}", Encoding.UTF8, "application/json");
        using var shutdownResponse = await http.PostAsync("shutdown", shutdownContent, cts.Token);
        Assert.Equal(HttpStatusCode.Accepted, shutdownResponse.StatusCode);

        var exitCode = await serveTask;
        Assert.Equal(0, exitCode);
    }

    private static async Task<string> ReadOwnershipAsync(TacitOptions opts, IServiceSystem sys)
    {
        var result = await RunServiceAsync(opts, sys, "service", "status", "--json");
        Assert.Equal(0, result.ExitCode);
        return JsonNode.Parse(result.Stdout)!["ownership"]!.GetValue<string>();
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunServiceAsync(
        TacitOptions options, IServiceSystem system, params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await CommandLine.RunAsync(args, options, new CliConsole(stdout, stderr), system);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static TacitOptions OptionsFor(TestHome home, string? serviceNameOverride = null) => new()
    {
        TacitHome = home.TacitHome,
        UserHome = home.UserHome,
        HostName = "workstation",
        Time = home.Clock,
        ServiceNameOverride = serviceNameOverride,
    };

    private static TacitStatus FakeStatus(string home, int pid, bool managed) => new(
        "2.5.0",
        new TacitFiles(home, Path.Combine(home, "config.yaml"), Path.Combine(home, "logs")),
        "workstation",
        null,
        [new RepoStatus("context", Path.Combine(home, "context"), RepoState.Local, 0, null)],
        null,
        null,
        0,
        new ContextStatus(0, 0, 0, 0, 0, 0),
        [],
        15,
        null,
        false,
        null,
        0,
        pid,
        managed);

    [Fact]
    public async Task MacOS_install_with_tray_writes_plist_and_app_bundle_and_uninstall_cleans_up()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/bin/tacit",
            PathEnv = "/opt/homebrew/bin:/usr/bin:/bin",
        };
        sys.ExistingFiles.Add("/opt/homebrew/bin/tacit-tray");
        var opts = OptionsFor(_home, serviceNameOverride: "io.tacitcontext.test");

        var install = await RunServiceAsync(opts, sys, "service", "install", "--tray", "--json");
        Assert.Equal(0, install.ExitCode);
        var installJson = JsonNode.Parse(install.Stdout)!;
        Assert.True(installJson["trayInstalled"]!.GetValue<bool>());

        var servicePlistPath = Path.Combine(opts.UserHome, "Library", "LaunchAgents", "io.tacitcontext.test.plist");
        Assert.False(sys.WrittenFiles.ContainsKey(servicePlistPath));

        var trayPlistPath = Path.Combine(opts.UserHome, "Library", "LaunchAgents", "io.tacitcontext.test.tray.plist");
        var appDir = Path.Combine(opts.UserHome, "Applications", "io.tacitcontext.test.app");
        Assert.True(sys.WrittenFiles.TryGetValue(trayPlistPath, out var trayPlist));
        Assert.Contains("<key>KeepAlive</key>", trayPlist, StringComparison.Ordinal);
        Assert.Contains("<false/>", trayPlist, StringComparison.Ordinal);
        Assert.Contains("<key>LimitLoadToSessionType</key>", trayPlist, StringComparison.Ordinal);
        Assert.Contains("<string>Aqua</string>", trayPlist, StringComparison.Ordinal);
        Assert.Contains("<string>/usr/bin/open</string>", trayPlist, StringComparison.Ordinal);
        Assert.Contains(appDir, trayPlist, StringComparison.Ordinal);

        var infoPlistPath = Path.Combine(appDir, "Contents", "Info.plist");
        var executablePath = Path.Combine(appDir, "Contents", "MacOS", "io.tacitcontext.test");
        var iconPath = Path.Combine(appDir, "Contents", "Resources", "AppIcon.icns");

        Assert.True(sys.WrittenFiles.TryGetValue(infoPlistPath, out var infoPlist));
        Assert.Contains("<key>CFBundlePackageType</key>", infoPlist, StringComparison.Ordinal);
        Assert.Contains("<string>APPL</string>", infoPlist, StringComparison.Ordinal);
        Assert.Contains("<key>LSUIElement</key>", infoPlist, StringComparison.Ordinal);
        Assert.Contains("<key>LSRequiresNativeExecution</key>", infoPlist, StringComparison.Ordinal);
        Assert.Contains("<key>LSArchitecturePriority</key>", infoPlist, StringComparison.Ordinal);
        Assert.DoesNotContain("<key>LSEnvironment</key>", infoPlist, StringComparison.Ordinal);

        Assert.Equal("/opt/homebrew/bin/tacit-tray", sys.Symlinks[executablePath]);
        Assert.False(sys.WrittenFiles.ContainsKey(executablePath));
        Assert.True(sys.WrittenBytes.TryGetValue(iconPath, out var iconBytes) && iconBytes.Length > 100);

        var customInfoPlist = ServiceTemplates.RenderMacAppInfoPlist(
            "io.tacitcontext.tray",
            "TacitContext",
            "TacitContext",
            "/tmp/custom & home",
            isCustomTacitHome: true);
        Assert.Contains("<key>LSEnvironment</key>", customInfoPlist, StringComparison.Ordinal);
        Assert.Contains("<key>TACIT_HOME</key>", customInfoPlist, StringComparison.Ordinal);
        Assert.Contains("/tmp/custom &amp; home", customInfoPlist, StringComparison.Ordinal);

        var status = await RunServiceAsync(opts, sys, "service", "status", "--json");
        Assert.Equal(0, status.ExitCode);
        var statusJson = JsonNode.Parse(status.Stdout)!;
        Assert.False(statusJson["installed"]!.GetValue<bool>());
        Assert.True(statusJson["trayInstalled"]!.GetValue<bool>());
        Assert.Equal(trayPlistPath, statusJson["trayConfigPath"]!.GetValue<string>());
        Assert.Contains(sys.Commands, c => c.Contains("lsregister -f ", StringComparison.Ordinal) && c.Contains(appDir, StringComparison.Ordinal));

        var uninstall = await RunServiceAsync(opts, sys, "service", "uninstall", "--json");
        Assert.Equal(0, uninstall.ExitCode);
        Assert.False(sys.FileExists(trayPlistPath));
        Assert.Contains(appDir, sys.DeletedDirectories);
    }

    [Fact]
    public async Task MacOS_half_installed_service_adds_tray_without_restarting_and_tolerates_non_aqua_bootstrap()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/opt/homebrew/bin/tacit",
            LaunchdLoaded = true,
            FailTrayBootstrap = true,
        };
        sys.ExistingFiles.Add("/opt/homebrew/bin/tacit-tray");
        var opts = OptionsFor(_home);
        var servicePlist = Path.Combine(opts.UserHome, "Library", "LaunchAgents", "io.tacitcontext.service.plist");
        sys.ExistingFiles.Add(servicePlist);
        sys.Probe = new PortProbeResult(true, FakeStatus(_home.TacitHome, pid: 4242, managed: true), false, null);

        var install = await RunServiceAsync(opts, sys, "service", "install", "--tray", "--json");
        Assert.Equal(0, install.ExitCode);
        // Existing managed service was not booted out or restarted.
        Assert.DoesNotContain(sys.Commands, c => c.Contains("bootout gui/501/io.tacitcontext.service", StringComparison.Ordinal));
        // Tray plist and .app bundle were still written despite non-Aqua bootstrap failure.
        Assert.True(sys.FileExists(Path.Combine(opts.UserHome, "Library", "LaunchAgents", "io.tacitcontext.tray.plist")));
        Assert.True(sys.WrittenBytes.ContainsKey(Path.Combine(opts.UserHome, "Applications", "TacitContext.app", "Contents", "Resources", "AppIcon.icns")));
    }

    [Fact]
    public async Task Windows_and_Linux_install_with_tray_and_uninstall_manage_platform_autostart()
    {
        var winSys = new FakeServiceSystem(ServicePlatform.Windows)
        {
            ExecutablePath = @"C:\Users\dev\scoop\apps\tacit\2.5.0\tacit.exe",
        };
        winSys.ExistingFiles.Add(@"C:\Users\dev\scoop\apps\tacit\current\tacit.exe");
        winSys.ExistingFiles.Add(@"C:\Users\dev\scoop\apps\tacit\2.5.0\tacit-tray.exe");
        winSys.ExistingFiles.Add(@"C:\Users\dev\scoop\apps\tacit\current\tacit-tray.exe");
        var winOpts = OptionsFor(_home, serviceNameOverride: @"\TacitContext\TestSvc");

        Assert.Equal(
            @"C:\Program Files\Tacit\tacit-tray.exe",
            ServiceManager.ParseWindowsRunExecutable(
                "    TacitContextTray    REG_SZ    \"C:\\Program Files\\Tacit\\tacit-tray.exe\" --home \"D:\\data\"",
                "TacitContextTray"));
        Assert.Equal(
            @"C:\tacit\tacit-tray.exe",
            ServiceManager.ParseWindowsRunExecutable(
                @"    TacitContextTray    REG_SZ    C:\tacit\tacit-tray.exe",
                "TacitContextTray"));

        var winInstall = await RunServiceAsync(winOpts, winSys, "service", "install", "--tray", "--json");
        Assert.Equal(0, winInstall.ExitCode);
        Assert.DoesNotContain(winSys.Commands, c => c.StartsWith("schtasks /Create", StringComparison.Ordinal));
        Assert.Contains(winSys.Commands, c => c.StartsWith("reg add ", StringComparison.Ordinal) && c.Contains("TacitContext-TestSvcTray", StringComparison.Ordinal) && c.Contains(@"current\tacit-tray.exe", StringComparison.Ordinal));
        Assert.Contains(winSys.DetachedLaunches, d => d.FileName.EndsWith(@"current\tacit-tray.exe", StringComparison.Ordinal));

        var winStatus = await RunServiceAsync(winOpts, winSys, "service", "status", "--json");
        Assert.Equal(0, winStatus.ExitCode);
        var winStatusJson = JsonNode.Parse(winStatus.Stdout)!;
        Assert.False(winStatusJson["installed"]!.GetValue<bool>());
        Assert.True(winStatusJson["trayInstalled"]!.GetValue<bool>());

        // Deleted executable should report trayInstalled=false instead of trusting the stale Run entry.
        winSys.ExistingFiles.Remove(@"C:\Users\dev\scoop\apps\tacit\current\tacit-tray.exe");
        var winMissingExeStatus = await RunServiceAsync(winOpts, winSys, "service", "status", "--json");
        Assert.Equal(0, winMissingExeStatus.ExitCode);
        Assert.False(JsonNode.Parse(winMissingExeStatus.Stdout)!["trayInstalled"]!.GetValue<bool>());

        // Malformed or empty REG_SZ command must not short-circuit as installed.
        winSys.WindowsRunValues["TacitContext-TestSvcTray"] = "\"C:\\unclosed\\tacit-tray.exe";
        var winMalformedStatus = await RunServiceAsync(winOpts, winSys, "service", "status", "--json");
        Assert.Equal(0, winMalformedStatus.ExitCode);
        Assert.False(JsonNode.Parse(winMalformedStatus.Stdout)!["trayInstalled"]!.GetValue<bool>());
        winSys.WindowsRunValues["TacitContext-TestSvcTray"] = string.Empty;
        var winEmptyStatus = await RunServiceAsync(winOpts, winSys, "service", "status", "--json");
        Assert.Equal(0, winEmptyStatus.ExitCode);
        Assert.False(JsonNode.Parse(winEmptyStatus.Stdout)!["trayInstalled"]!.GetValue<bool>());

        var winUninstall = await RunServiceAsync(winOpts, winSys, "service", "uninstall", "--json");
        Assert.Equal(0, winUninstall.ExitCode);
        Assert.Contains(winSys.Commands, c => c.StartsWith("reg delete ", StringComparison.Ordinal) && c.Contains("TacitContext-TestSvcTray", StringComparison.Ordinal));

        var linuxSys = new FakeServiceSystem(ServicePlatform.Linux)
        {
            ExecutablePath = "/usr/local/bin/tacit",
            XdgConfigHome = "/custom/xdg",
        };
        linuxSys.ExistingFiles.Add("/usr/local/bin/tacit-tray");
        var linuxOpts = OptionsFor(_home, serviceNameOverride: "tacit-test");

        var linuxInstall = await RunServiceAsync(linuxOpts, linuxSys, "service", "install", "--tray", "--json");
        Assert.Equal(0, linuxInstall.ExitCode);
        Assert.DoesNotContain(linuxSys.Commands, c => c.StartsWith("systemctl ", StringComparison.Ordinal));
        var desktopPath = Path.Combine("/custom/xdg", "autostart", "tacit-test-tray.desktop");
        Assert.True(linuxSys.WrittenFiles.TryGetValue(desktopPath, out var desktop));
        Assert.Contains("Type=Application", desktop, StringComparison.Ordinal);
        Assert.Contains("/usr/local/bin/tacit-tray", desktop, StringComparison.Ordinal);
        Assert.Contains(linuxSys.DetachedLaunches, d => d.FileName == "/usr/local/bin/tacit-tray");

        var linuxStatus = await RunServiceAsync(linuxOpts, linuxSys, "service", "status", "--json");
        Assert.Equal(0, linuxStatus.ExitCode);
        var linuxStatusJson = JsonNode.Parse(linuxStatus.Stdout)!;
        Assert.False(linuxStatusJson["installed"]!.GetValue<bool>());
        Assert.True(linuxStatusJson["trayInstalled"]!.GetValue<bool>());

        linuxSys.WrittenFiles[desktopPath] = desktop + "Hidden=true\n";
        var linuxHiddenStatus = await RunServiceAsync(linuxOpts, linuxSys, "service", "status", "--json");
        Assert.Equal(0, linuxHiddenStatus.ExitCode);
        Assert.False(JsonNode.Parse(linuxHiddenStatus.Stdout)!["trayInstalled"]!.GetValue<bool>());

        var linuxUninstall = await RunServiceAsync(linuxOpts, linuxSys, "service", "uninstall", "--json");
        Assert.Equal(0, linuxUninstall.ExitCode);
        Assert.False(linuxSys.FileExists(desktopPath));
    }

    [Fact]
    public async Task Missing_tray_binary_fails_cleanly_and_tacit_tray_launches_detached()
    {
        var sys = new FakeServiceSystem(ServicePlatform.MacOS)
        {
            ExecutablePath = "/usr/local/bin/tacit",
        };
        var opts = OptionsFor(_home);

        var installFail = await RunServiceAsync(opts, sys, "service", "install", "--tray");
        Assert.Equal(1, installFail.ExitCode);
        Assert.Contains("tacit-tray", installFail.Stderr, StringComparison.Ordinal);
        Assert.Empty(sys.WrittenFiles);

        var launchFail = await RunServiceAsync(opts, sys, "tray");
        Assert.Equal(1, launchFail.ExitCode);
        Assert.Contains("tacit-tray", launchFail.Stderr, StringComparison.Ordinal);

        sys.ExistingFiles.Add("/usr/local/bin/tacit-tray");
        var launchOk = await RunServiceAsync(opts, sys, "tray", "--no-autostart");
        Assert.Equal(0, launchOk.ExitCode);
        var detached = Assert.Single(sys.DetachedLaunches);
        Assert.Equal("/usr/local/bin/tacit-tray", detached.FileName);
        Assert.Contains("--no-autostart", detached.Arguments);
    }

    private sealed class FakeServiceSystem(ServicePlatform platform) : IServiceSystem
    {
        public ServicePlatform Platform { get; } = platform;
        public string ExecutablePath { get; set; } = "/usr/local/bin/tacit";
        public string? PathEnv { get; set; } = "/usr/local/bin:/usr/bin:/bin";
        public string? XdgConfigHome { get; set; }
        public bool LaunchdLoaded { get; set; }
        public bool FailTrayBootstrap { get; set; }
        public bool SystemdAvailable { get; set; } = true;
        public bool SystemdActive { get; set; }
        public bool WindowsTaskExists { get; set; }
        public Dictionary<string, string> WindowsRunValues { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool ShutdownStopsPort { get; set; } = true;
        public bool KillStopsPort { get; set; } = true;
        public int ShutdownCalls { get; private set; }
        public List<int> KilledPids { get; } = [];
        public List<string> Commands { get; } = [];
        public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> ExistingDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> DeletedDirectories { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> WrittenFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte[]> WrittenBytes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Symlinks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string FileName, IReadOnlyList<string> Arguments)> DetachedLaunches { get; } = [];
        public PortProbeResult Probe { get; set; } = new(false, null, false, null);

        public string GetUnixUid() => "501";
        public string GetWindowsUserSid() => "S-1-5-21-1000-2000-3000-1001";
        public bool FileExists(string path) => ExistingFiles.Contains(path) || WrittenFiles.ContainsKey(path) || WrittenBytes.ContainsKey(path);
        public bool DirectoryExists(string path) => ExistingDirectories.Contains(path);
        public string? ReadAllText(string path) => WrittenFiles.TryGetValue(path, out var content) ? content : null;
        public void EnsureDirectory(string path) => ExistingDirectories.Add(path);

        public void WriteAllText(string path, string content, Encoding encoding)
        {
            WrittenFiles[path] = content;
            ExistingFiles.Add(path);
        }

        public void WriteAllBytes(string path, byte[] content)
        {
            WrittenBytes[path] = content;
            ExistingFiles.Add(path);
        }

        public void CreateSymbolicLink(string path, string pathToTarget)
        {
            DeleteFileIfExists(path);
            Symlinks[path] = pathToTarget;
            ExistingFiles.Add(path);
        }

        public void DeleteFileIfExists(string path)
        {
            WrittenFiles.Remove(path);
            WrittenBytes.Remove(path);
            Symlinks.Remove(path);
            ExistingFiles.Remove(path);
        }

        public void DeleteDirectoryIfExists(string path)
        {
            DeletedDirectories.Add(path);
            ExistingDirectories.Remove(path);
        }

        public string? ResolveLinkTarget(string path) => Symlinks.TryGetValue(path, out var target) ? target : null;

        public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
        {
            DetachedLaunches.Add((fileName, arguments.ToArray()));
            return true;
        }

        public Task<ProcessOutcome> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
        {
            var full = $"{fileName} {string.Join(' ', arguments)}";
            Commands.Add(full);

            if (fileName == "launchctl")
            {
                if (arguments[0] == "print")
                    return Task.FromResult(new ProcessOutcome(LaunchdLoaded ? 0 : 113, string.Empty, string.Empty));
                if (arguments[0] == "bootout")
                {
                    if (!arguments[1].EndsWith(".tray", StringComparison.Ordinal))
                    {
                        LaunchdLoaded = false;
                        Probe = new PortProbeResult(false, null, false, null);
                    }
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
                if (arguments[0] == "bootstrap")
                {
                    if (FailTrayBootstrap && arguments[2].EndsWith(".tray.plist", StringComparison.Ordinal))
                        return Task.FromResult(new ProcessOutcome(5, string.Empty, "Bootstrap failed: 5: Input/output error"));
                    LaunchdLoaded = true;
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            if (fileName == "reg")
            {
                if (arguments[0] == "query")
                {
                    var nameIdx = arguments.ToList().IndexOf("/v");
                    var valueName = nameIdx >= 0 && nameIdx + 1 < arguments.Count ? arguments[nameIdx + 1] : string.Empty;
                    if (!WindowsRunValues.TryGetValue(valueName, out var cmd))
                        return Task.FromResult(new ProcessOutcome(1, string.Empty, string.Empty));
                    return Task.FromResult(new ProcessOutcome(0, $"    {valueName}    REG_SZ    {cmd}\r\n", string.Empty));
                }
                if (arguments[0] == "add")
                {
                    var argsList = arguments.ToList();
                    var nameIdx = argsList.IndexOf("/v");
                    var dataIdx = argsList.IndexOf("/d");
                    if (nameIdx >= 0 && nameIdx + 1 < argsList.Count && dataIdx >= 0 && dataIdx + 1 < argsList.Count)
                        WindowsRunValues[argsList[nameIdx + 1]] = argsList[dataIdx + 1];
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
                if (arguments[0] == "delete")
                {
                    var nameIdx = arguments.ToList().IndexOf("/v");
                    if (nameIdx >= 0 && nameIdx + 1 < arguments.Count)
                        WindowsRunValues.Remove(arguments[nameIdx + 1]);
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
            }

            if (fileName == "systemctl")
            {
                if (arguments.Contains("show-environment"))
                    return Task.FromResult(new ProcessOutcome(SystemdAvailable ? 0 : 1, string.Empty, SystemdAvailable ? string.Empty : "Failed to connect to bus"));
                if (arguments.Contains("is-active"))
                    return Task.FromResult(new ProcessOutcome(SystemdActive ? 0 : 3, string.Empty, string.Empty));
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            if (fileName == "schtasks")
            {
                if (arguments[0] == "/Query")
                    return Task.FromResult(new ProcessOutcome(WindowsTaskExists ? 0 : 1, string.Empty, string.Empty));
                if (arguments[0] == "/Create")
                {
                    WindowsTaskExists = true;
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
                if (arguments[0] == "/Delete")
                {
                    WindowsTaskExists = false;
                    return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
                }
                return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
            }

            return Task.FromResult(new ProcessOutcome(0, string.Empty, string.Empty));
        }

        public bool TryKillProcessTree(int pid)
        {
            KilledPids.Add(pid);
            if (KillStopsPort)
                Probe = new PortProbeResult(false, null, false, null);
            return true;
        }

        public Task<PortProbeResult> ProbeStatusAsync(int port, CancellationToken cancellationToken) => Task.FromResult(Probe);

        public Task<bool> RequestShutdownAsync(int port, CancellationToken cancellationToken)
        {
            ShutdownCalls++;
            if (ShutdownStopsPort)
                Probe = new PortProbeResult(false, null, false, null);
            return Task.FromResult(true);
        }

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
