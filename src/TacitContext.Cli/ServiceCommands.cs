using System.Text.Json;
using ConsoleAppFramework;
using TacitContext.Cli.Service;

namespace TacitContext.Cli;

/// <summary>User-level OS background service management commands (`tacit service ...`).</summary>
internal sealed class ServiceCommands(CommandRunner run, IServiceSystem system)
{
    private ServiceManager Manager => new(run.Options, system);

    [Command("service install")]
    public Task<int> Install(bool noStart = false, bool tray = false, bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var reply = await Manager.InstallAsync(noStart, tray, cancellationToken);
        return WriteAction(reply, json);
    });

    [Command("tray")]
    public Task<int> Tray(bool noAutostart = false) => run.Execute(() =>
    {
        var reply = Manager.LaunchTray(noAutostart);
        run.Console.Out.WriteLine(run.Console.OutStyle.Ok(reply.Message));
        return Task.FromResult(0);
    });

    [Command("service uninstall")]
    public Task<int> Uninstall(bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var reply = await Manager.UninstallAsync(cancellationToken);
        return WriteAction(reply, json);
    });

    [Command("service start")]
    public Task<int> Start(bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var reply = await Manager.StartAsync(cancellationToken);
        return WriteAction(reply, json);
    });

    [Command("service stop")]
    public Task<int> Stop(bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var reply = await Manager.StopAsync(cancellationToken);
        return WriteAction(reply, json);
    });

    [Command("service restart")]
    public Task<int> Restart(bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var reply = await Manager.RestartAsync(cancellationToken);
        return WriteAction(reply, json);
    });

    [Command("service status")]
    public Task<int> Status(bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        var status = await Manager.StatusAsync(cancellationToken);
        if (json)
        {
            run.Console.Out.WriteLine(JsonSerializer.Serialize(status, CliJson.Default.ServiceStatusReply));
            return 0;
        }

        var style = run.Console.OutStyle;
        var badge = status.Ownership switch
        {
            ServiceOwnership.Managed => style.Green("running (managed)"),
            ServiceOwnership.External => style.Yellow("running (external)"),
            ServiceOwnership.Conflict => style.Red("conflict"),
            _ => style.Dim("stopped"),
        };

        run.Console.Out.WriteLine($"{style.Bold("Service:")} {badge}");
        run.Console.Out.WriteLine($"  {style.Dim("Platform:")}   {status.Platform}");
        run.Console.Out.WriteLine($"  {style.Dim("Name:")}       {status.ServiceName}");
        run.Console.Out.WriteLine($"  {style.Dim("Installed:")}  {(status.Installed ? "yes" : "no")} ({status.ConfigPath})");
        run.Console.Out.WriteLine($"  {style.Dim("Tray:")}       {(status.TrayInstalled ? "yes" : "no")} ({status.TrayConfigPath})");
        run.Console.Out.WriteLine($"  {style.Dim("Port:")}       {status.Port}");
        if (status.Pid is { } pid)
            run.Console.Out.WriteLine($"  {style.Dim("PID:")}        {pid}{(status.Version is not null ? $" (v{status.Version})" : string.Empty)}");
        if (!string.IsNullOrWhiteSpace(status.Detail))
            run.Console.Out.WriteLine($"  {style.Dim("Note:")}       {status.Detail}");
        return 0;
    });

    private int WriteAction(ServiceActionReply reply, bool json)
    {
        if (json)
        {
            run.Console.Out.WriteLine(JsonSerializer.Serialize(reply, CliJson.Default.ServiceActionReply));
            return 0;
        }

        run.Console.Out.WriteLine(run.Console.OutStyle.Ok(reply.Message));
        return 0;
    }
}
