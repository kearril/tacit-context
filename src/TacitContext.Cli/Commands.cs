using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using TacitContext.Core.Documents;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Transcripts;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

/// <summary>Setting up, running and looking after the service.</summary>
internal sealed partial class Commands(CommandRunner run)
{
    private CliConsole Console => run.Console;

    /// <summary>TacitContext's command line. Exit codes: 0 success, 1 failed, 2 usage error.</summary>
    [Command("")]
    public Task<int> Unknown(ConsoleAppContext context) => run.Execute(() =>
    {
        throw new UsageException(context.CommandArguments is { Length: > 0 } rest
            ? $"Unknown command '{rest[0]}'."
            : "No command given.");
    });

    /// <summary>Print the offline guide for explaining TacitContext and daily usage to users. Needs no running service.</summary>
    [Command("docs how-to-use")]
    public Task<int> DocsHowToUse() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderHowToUse(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    /// <summary>Print the offline agent reference for searching and inspecting pages and transcripts. Needs no running service.</summary>
    [Command("docs how-to-search")]
    public Task<int> DocsHowToSearch() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderSearch(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    /// <summary>Print the offline agent reference for creating, updating and validating context. Needs no running service.</summary>
    [Command("docs how-to-write")]
    public Task<int> DocsHowToWrite() => run.Execute(() =>
    {
        Console.Out.Write(AgentGuide.RenderWrite(AgentGuide.ResolveContextPath(run.Options), Console.OutStyle));
        return Task.FromResult(0);
    });

    /// <summary>
    /// Create ~/.tacit: config.yaml with only what differs from the defaults, and the context and raw git repositories. A folder that already is a
    /// repository is used as it is; with a remote, an empty folder is cloned from it.
    /// </summary>
    /// <param name="context">Context repository folder (default ~/.tacit/context).</param>
    /// <param name="raw">Transcript repository folder (default ~/.tacit/raw).</param>
    /// <param name="contextRemote">Git address to clone the context repository from, or to set as its origin when empty.</param>
    /// <param name="rawRemote">Git address to clone the transcript repository from, or to set as its origin when empty.</param>
    [Command("init")]
    public Task<int> Init(string? context = null, string? raw = null, string? contextRemote = null, string? rawRemote = null, CancellationToken cancellationToken = default) =>
        run.Execute(async () =>
        {
            var targets = new InitTargets(context, raw, Remote(contextRemote), Remote(rawRemote));
            var hasRemote = targets.ContextRemote is not null || targets.RawRemote is not null;
            var report = hasRemote
                ? await run.SpinAsync("Initializing repositories...", json: false, () => TacitInit.RunAsync(run.Options, targets, cancellationToken))
                : await TacitInit.RunAsync(run.Options, targets, cancellationToken);
            Console.Out.WriteLine(FormatInitReport(report, Console.OutStyle));
            return 0;
        });

    private static string FormatInitReport(string report, TerminalStyle style)
    {
        if (!style.Interactive)
            return report;

        var lines = report.ReplaceLineEndings("\n").Split('\n');
        var formatted = new StringBuilder(report.Length + 64);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                formatted.Append('\n');
            var line = lines[i];
            if (line.StartsWith("Next:", StringComparison.Ordinal))
                formatted.Append(style.Dim(line));
            else if (line.Length > 0)
                formatted.Append(style.Ok(line));
        }
        return formatted.ToString();
    }

    private static string? Remote(string? remote) =>
        remote is not null && string.IsNullOrWhiteSpace(remote) ? throw new UsageException("A remote needs a git address, but the value is empty.") : remote?.Trim();

    /// <summary>
    /// Check a context repository (and config.yaml when --context is omitted) without the service: format problems,
    /// links to missing pages, and invalid apply-tag prefixes. Exits 0 when there are none, 1 otherwise. Only reads.
    /// </summary>
    /// <param name="context">Context repository folder (default: context.path in config.yaml).</param>
    /// <param name="json">Print machine-readable JSON.</param>
    [Command("check")]
    public Task<int> Check(string? context = null, bool json = false) => run.Execute(() =>
    {
        string path;
        IReadOnlyList<string> configProblems;
        if (context is not null)
        {
            path = Path.GetFullPath(context);
            configProblems = [];
        }
        else
        {
            (var resolved, configProblems) = SettingsLoader.CheckConfig(run.Options);
            path = Path.GetFullPath(resolved);
        }

        var problems = ContextCheck.Run(path);
        var total = configProblems.Count + problems.Count;
        var ok = total == 0;
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new CheckReply(path, ok, configProblems, problems), CliJson.Default.CheckReply));
        }
        else if (Console.OutStyle.Interactive)
        {
            var style = Console.OutStyle;
            if (configProblems.Count > 0)
            {
                Console.Out.WriteLine(style.Bold($"{SettingsLoader.PathOf(run.Options.TacitHome)}:"));
                foreach (var problem in configProblems)
                    Console.Out.WriteLine($"  {style.FailIcon} {problem}");
            }
            if (problems.Count > 0)
            {
                if (configProblems.Count > 0)
                {
                    Console.Out.WriteLine();
                    Console.Out.WriteLine(style.Bold($"{path}:"));
                }
                foreach (var problem in problems)
                    Console.Out.WriteLine($"  {style.FailIcon} {problem}");
            }
            if (!ok)
                Console.Out.WriteLine();
            Console.Out.WriteLine(ok
                ? $"{style.OkIcon} {path}: no problems."
                : $"{style.FailIcon} {style.Red($"{path}: {total} problem(s).")}");
        }
        else
        {
            if (configProblems.Count > 0)
            {
                Console.Out.WriteLine($"{SettingsLoader.PathOf(run.Options.TacitHome)}:");
                foreach (var problem in configProblems)
                    Console.Out.WriteLine($"  - {problem}");
            }
            foreach (var problem in problems)
                Console.Out.WriteLine(problem);
            Console.Out.WriteLine(ok ? $"{path}: no problems." : $"{path}: {total} problem(s).");
        }

        return Task.FromResult(ok ? 0 : 1);
    });

    /// <summary>
    /// Sync now: pull, then push. A paused repository says where its conflict is; resolve it with git, then sync again.
    /// Exit code 1 when a repository stays offline or paused.
    /// </summary>
    /// <param name="repo">context, raw or all.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("sync")]
    public Task<int> Sync(string repo = "all", bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        var target = repo.ToLowerInvariant() switch
        {
            "all" => SyncTarget.All,
            "context" => SyncTarget.Context,
            "raw" => SyncTarget.Raw,
            _ => throw new UsageException($"Invalid --repo '{repo}'. Valid values: context, raw, all."),
        };
        var label = target == SyncTarget.All ? "Syncing repositories..." : $"Syncing {repo.ToLowerInvariant()}...";
        var reply = await run.SpinAsync(label, json, () => api.SendAsync(HttpMethod.Post, "sync", new SyncBody(target), cancellationToken));
        var synced = reply.Read<SyncReply>();
        Console.Out.WriteLine(json
            ? reply.Json
            : string.Join('\n', synced.Repos.Select(status => FormatRepoLine(status, Console.OutStyle, showPulled: true))));
        return synced.Repos.Any(status => status.State is RepoState.Offline or RepoState.Paused) ? 1 : 0;
    });

    /// <summary>Capture configured clients' sessions into raw/ now. Exit code 1 if any client plugin fails.</summary>
    /// <param name="client">Scan only this configured client.</param>
    /// <param name="force">Capture active sessions immediately without waiting for the idle window.</param>
    /// <param name="rescan">Ignore saved cursors and re-parse all current source sessions without deleting old archives.</param>
    /// <param name="dryRun">Count what a scan would capture, and write nothing.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw scan")]
    public Task<int> Scan(string? client = null, bool force = false, bool rescan = false, bool dryRun = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new UsageException("--client must not be blank.");
        var verb = dryRun ? "Checking" : "Scanning";
        var label = string.IsNullOrWhiteSpace(client) ? $"{verb} transcripts..." : $"{verb} {client} transcripts...";
        var reply = await run.SpinAsync(label, json, () => api.SendAsync(HttpMethod.Post, "raw/scan", new ScanBody(dryRun, force, rescan, client), cancellationToken));
        var scan = reply.Read<TranscriptScan>();
        if (json)
        {
            Console.Out.WriteLine(reply.Json);
        }
        else if (Console.OutStyle.Interactive)
        {
            Console.Out.WriteLine(FormatScanInteractive(scan, dryRun, Console.OutStyle));
        }
        else
        {
            var text = new StringBuilder();
            text.Append($"{(dryRun ? "Would add" : "Added")} {scan.Added} and {(dryRun ? "update" : "updated")} {scan.Updated} transcripts; ")
                .Append($"{scan.Skipped} skipped; {scan.Waiting} active; {scan.Redactions} secrets redacted.");
            foreach (var item in scan.Clients)
            {
                text.Append('\n').Append("  ").Append(item.Client).Append(": ");
                if (item.Error is not null)
                {
                    text.Append("error: ").Append(item.Error);
                }
                else
                {
                    text.Append($"+{item.Added} ~{item.Updated} skipped {item.Skipped} active {item.Waiting}");
                    if (item.Redactions > 0)
                        text.Append($" redacted {item.Redactions}");
                }
            }

            Console.Out.WriteLine(text.ToString());
        }

        return scan.Clients.Any(item => item.Error is not null) ? 1 : 0;
    });

    private static string FormatScanInteractive(TranscriptScan scan, bool dryRun, TerminalStyle style)
    {
        var hasError = scan.Clients.Any(item => item.Error is not null);
        var text = new StringBuilder();
        text.Append(hasError ? style.FailIcon : style.OkIcon).Append(' ')
            .Append($"{(dryRun ? "Would add" : "Added")} {scan.Added} and {(dryRun ? "update" : "updated")} {scan.Updated} transcripts; ")
            .Append($"{scan.Skipped} skipped; {scan.Waiting} active; {scan.Redactions} secrets redacted.");

        if (scan.Clients.Count == 0)
            return text.ToString();

        var hasRedactions = scan.Clients.Any(item => item.Redactions > 0);
        var columns = new List<TableColumn>
        {
            new("CLIENT"),
            new("ADDED", RightAlign: true),
            new("UPDATED", RightAlign: true),
            new("SKIPPED", RightAlign: true),
            new("ACTIVE", RightAlign: true),
        };
        if (hasRedactions)
            columns.Add(new("REDACTED", RightAlign: true));

        var rows = new List<TableRow>(scan.Clients.Count);
        foreach (var item in scan.Clients)
        {
            if (item.Error is not null)
            {
                var cells = new List<TableCell>
                {
                    TableCell.Styled($"{style.FailIcon} {style.Accent(item.Client)}"),
                    new("error", style.Red),
                    TableCell.Empty,
                    TableCell.Empty,
                    TableCell.Empty,
                };
                if (hasRedactions)
                    cells.Add(TableCell.Empty);
                rows.Add(new TableRow(cells, $"  {style.Red(style.Branch)} {item.Error}"));
                continue;
            }

            var okCells = new List<TableCell>
            {
                TableCell.Styled($"{style.OkIcon} {style.Accent(item.Client)}"),
                new($"+{item.Added}", item.Added > 0 ? style.Green : style.Dim),
                new($"~{item.Updated}", item.Updated > 0 ? style.Accent : style.Dim),
                new(item.Skipped.ToString(CultureInfo.InvariantCulture), style.Dim),
                new(item.Waiting.ToString(CultureInfo.InvariantCulture), item.Waiting > 0 ? style.Yellow : style.Dim),
            };
            if (hasRedactions)
                okCells.Add(new(item.Redactions.ToString(CultureInfo.InvariantCulture), item.Redactions > 0 ? style.Yellow : style.Dim));
            rows.Add(new TableRow(okCells));
        }

        text.Append('\n');
        style.AppendTable(text, columns, rows, indent: 2);
        return text.ToString().TrimEnd();
    }

    /// <summary>Clear captured transcripts on this machine: one session by id, one client, or all of this machine's archives. Requires --yes.</summary>
    /// <param name="id">Single transcript short id (raw:&lt;hash8&gt;) or canonical id (no #L range).</param>
    /// <param name="client">Clear all transcripts and watermarks for this client on this machine.</param>
    /// <param name="yes">Confirm destructive deletion on this machine.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw clear")]
    public Task<int> RawClear([Argument] string? id = null, string? client = null, bool yes = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (id is not null && string.IsNullOrWhiteSpace(id))
            throw new UsageException("id must not be blank.");
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new UsageException("--client must not be blank.");
        if (id is not null && client is not null)
            throw new UsageException("Specify either an id or --client, not both.");
        if (id is not null && !RawIndex.TryParseRawTarget(id, allowLineRange: false, out _, out var idError, "Clearing a transcript"))
            throw new UsageException(idError);
        if (!yes)
        {
            var target = id is not null ? $"session {id}" : client is not null ? $"all {client} sessions on this machine" : "all sessions on this machine";
            throw new UsageException($"Refusing to clear {target} without --yes. Pass --yes to confirm.");
        }

        return run.Print<RawClearResult>(
            await api.SendAsync(HttpMethod.Post, "raw/clear", new ClearRawBody(id, client), cancellationToken), json,
            result => Console.OutStyle.Ok($"Cleared {result.Removed} transcript{(result.Removed == 1 ? "" : "s")} ({result.Scope})."));
    });

    /// <summary>Rebuild this machine's raw transcript index, cache/index.db, from raw/.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("reindex")]
    public Task<int> Reindex(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<ReindexReply>(
            await run.SpinAsync("Rebuilding index...", json, () => api.PostAsync("reindex", cancellationToken)), json,
            counts => Console.OutStyle.Ok($"Indexed {counts.Transcripts} transcript{(counts.Transcripts == 1 ? "" : "s")}; vectors follow in the background.")));
}
