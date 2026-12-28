using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using TacitContext.Core.Service;

namespace TacitContext.Cli.Service;

internal enum ServicePlatform
{
    MacOS,
    Linux,
    Windows,
}

internal sealed record ProcessOutcome(int ExitCode, string StdOut, string StdErr);

internal sealed record PortProbeResult(
    bool Reachable,
    TacitStatus? Status,
    bool NonTacitResponse,
    string? Detail);

/// <summary>
/// Testable OS, filesystem, process, and loopback HTTP boundary for `tacit service`.
/// </summary>
internal interface IServiceSystem
{
    ServicePlatform Platform { get; }
    string ExecutablePath { get; }
    string? PathEnv { get; }
    string? XdgConfigHome { get; }
    string GetUnixUid();
    string GetWindowsUserSid();
    bool FileExists(string path);
    bool DirectoryExists(string path);
    string? ReadAllText(string path);
    void EnsureDirectory(string path);
    void WriteAllText(string path, string content, Encoding encoding);
    void WriteAllBytes(string path, byte[] content);
    void CreateSymbolicLink(string path, string pathToTarget);
    void DeleteFileIfExists(string path);
    void DeleteDirectoryIfExists(string path);
    string? ResolveLinkTarget(string path);
    bool StartDetached(string fileName, IReadOnlyList<string> arguments);
    Task<ProcessOutcome> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
    bool TryKillProcessTree(int pid);
    Task<PortProbeResult> ProbeStatusAsync(int port, CancellationToken cancellationToken);
    Task<bool> RequestShutdownAsync(int port, CancellationToken cancellationToken);
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

internal sealed class RealServiceSystem : IServiceSystem
{
    // Windows loopback connect() retries ~2s before returning WSAECONNREFUSED for an unbound port.
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan ProbeConnectTimeout = TimeSpan.FromSeconds(5);

    public ServicePlatform Platform =>
        OperatingSystem.IsMacOS() ? ServicePlatform.MacOS
        : OperatingSystem.IsWindows() ? ServicePlatform.Windows
        : ServicePlatform.Linux;

    public string ExecutablePath =>
        Environment.ProcessPath ?? throw new InvalidOperationException("Could not determine the current tacit executable path.");

    public string? PathEnv => Environment.GetEnvironmentVariable("PATH");

    public string? XdgConfigHome => Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");

    public string GetUnixUid()
    {
        if (OperatingSystem.IsWindows())
            return string.Empty;
        return GetEffectiveUid().ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public string GetWindowsUserSid()
    {
        if (!OperatingSystem.IsWindows())
            return string.Empty;
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? identity.Name;
    }

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string? ReadAllText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public void EnsureDirectory(string path) => Directory.CreateDirectory(path);

    public void WriteAllText(string path, string content, Encoding encoding) => File.WriteAllText(path, content, encoding);

    public void WriteAllBytes(string path, byte[] content) => File.WriteAllBytes(path, content);

    public void CreateSymbolicLink(string path, string pathToTarget)
    {
        DeleteFileIfExists(path);
        File.CreateSymbolicLink(path, pathToTarget);
    }

    public void DeleteFileIfExists(string path)
    {
        if (File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            File.Delete(path);
    }

    public void DeleteDirectoryIfExists(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    public string? ResolveLinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        }
        catch
        {
            return null;
        }
    }

    public bool StartDetached(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(startInfo);
            return process is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return false;
        }
    }

    public async Task<ProcessOutcome> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        foreach (var arg in arguments)
            process.StartInfo.ArgumentList.Add(arg);

        try
        {
            if (!process.Start())
                return new ProcessOutcome(-1, string.Empty, $"Failed to start '{fileName}'.");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return new ProcessOutcome(-1, string.Empty, e.Message);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return new ProcessOutcome(process.ExitCode, await stdoutTask, await stderrTask);
    }

    public bool TryKillProcessTree(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill(entireProcessTree: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<PortProbeResult> ProbeStatusAsync(int port, CancellationToken cancellationToken)
    {
        using var http = CreateLoopbackClient(port);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            using var response = await http.GetAsync("status", timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            if (response.StatusCode == HttpStatusCode.OK && ServiceClient.Parse<TacitStatus>(text) is { } status)
                return new PortProbeResult(true, status, false, null);
            return new PortProbeResult(true, null, true, $"Port {port} answered with HTTP {(int)response.StatusCode}, not as tacit serve.");
        }
        catch (HttpRequestException e) when (IsConnectionRefused(e))
        {
            return new PortProbeResult(false, null, false, null);
        }
        catch (HttpRequestException e)
        {
            return new PortProbeResult(true, null, true, $"Port {port} is in use by another program ({e.GetBaseException().Message}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PortProbeResult(true, null, true, $"Port {port} accepted a connection but did not answer within {ProbeTimeout.TotalSeconds:0}s.");
        }
    }

    private static bool IsConnectionRefused(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
                return true;
        }
        return false;
    }

    public async Task<bool> RequestShutdownAsync(int port, CancellationToken cancellationToken)
    {
        using var http = CreateLoopbackClient(port);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await http.PostAsync("shutdown", content, timeout.Token);
            return response.StatusCode == HttpStatusCode.Accepted;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, cancellationToken);

    private static HttpClient CreateLoopbackClient(int port) => new(new SocketsHttpHandler
    {
        ConnectTimeout = ProbeConnectTimeout,
        UseProxy = false,
    })
    {
        BaseAddress = new Uri($"http://127.0.0.1:{port}/api/"),
        Timeout = Timeout.InfiniteTimeSpan,
    };

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUid();
}
