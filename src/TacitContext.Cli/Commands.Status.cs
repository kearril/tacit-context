using System.Globalization;
using System.Text;
using System.Text.Json;
using ConsoleAppFramework;
using TacitContext.Core;
using TacitContext.Core.Models;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

internal sealed partial class Commands
{
    /// <summary>Show the service: paths, repositories, models, context counts, index coverage and clients.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("status")]
    public Task<int> Status(bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
        run.Print<TacitStatus>(await api.GetAsync("status", cancellationToken), json, status => StatusText(status, Console.OutStyle, run.Options.Time.GetUtcNow())));

    private static string StatusText(TacitStatus status, TerminalStyle style, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append(style.Bold($"tacit {status.Version} on {status.Machine}"));
        if (status.Description is not null)
            text.Append(style.Dim($" ({status.Description})"));
        text.Append('\n');
        text.Append("  ").Append(style.Dim("config")).Append("  ").Append(status.Files.Config).Append('\n');
        text.Append("  ").Append(style.Dim("logs")).Append("    ").Append(status.Files.Logs).Append('\n');

        if (status.Repos.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Repositories:")).Append('\n');
            foreach (var repo in status.Repos)
                text.Append(FormatRepoLine(repo, style, showPulled: false, indent: "  ")).Append('\n');
        }

        text.Append('\n').Append(style.Heading("Models:")).Append('\n');
        AppendModelLine(text, "embedding", "  ", status.Embedding, style);
        AppendModelLine(text, "decision", "   ", status.Decision, style);

        var ctx = status.Context;
        var indexLine = FormatIndexLine(ctx, status.Embedding is not null, style);
        text.Append('\n').Append(style.Heading("Context:")).Append('\n');
        text.Append("  ").Append(style.Accent("pages")).Append("        ").Append(ctx.Pages).Append('\n');
        text.Append("  ").Append(style.Accent("workstreams")).Append("  ").Append($"{ctx.ActiveWorkstreams} active ({ctx.TotalWorkstreams} total)").Append('\n');
        text.Append("  ").Append(style.Accent("transcripts")).Append("  ").Append($"{status.Transcripts} on this machine ({ctx.TotalTranscripts} total)").Append('\n');
        text.Append("  ").Append(style.Accent("index")).Append("        ").Append(indexLine).Append('\n');

        if (status.Clients.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Clients:")).Append('\n');
            var nameWidth = Math.Clamp(status.Clients.Max(client => TerminalStyle.DisplayWidth(client.Name)), 8, 16);
            foreach (var client in status.Clients)
            {
                var (capture, errorLine) = FormatClientCapture(client, status.ScanMinutes, style, now);
                if (style.Interactive)
                {
                    var block = client.Injected
                        ? $"{style.OkIcon} {style.Green("block injected")}"
                        : $"{style.WarnIcon} {style.Yellow("block missing")}";
                    text.Append("  ")
                        .Append(style.Accent(client.Name))
                        .Append(' ', Math.Max(2, nameWidth - TerminalStyle.DisplayWidth(client.Name) + 2))
                        .Append(style.Dim(client.ContextFile))
                        .Append('\n')
                        .Append("  ").Append(style.Dim(style.Branch)).Append(' ')
                        .Append(block)
                        .Append(style.Dim(style.Dot))
                        .Append(capture)
                        .Append('\n');
                    if (errorLine is not null)
                        text.Append("     ").Append(style.Red(style.Branch)).Append(' ').Append(errorLine).Append('\n');
                }
                else
                {
                    var block = client.Injected ? style.Green("block injected") : style.Yellow("block missing");
                    text.Append("  ")
                        .Append(style.Accent(client.Name))
                        .Append(' ', Math.Max(2, nameWidth - TerminalStyle.DisplayWidth(client.Name) + 2))
                        .Append(client.ContextFile)
                        .Append(style.Dim(" · "))
                        .Append(block)
                        .Append(style.Dim(" · "))
                        .Append(capture)
                        .Append('\n');
                    if (errorLine is not null)
                        text.Append("    ").Append(errorLine).Append('\n');
                }
            }
        }

        var notices = new List<string>();
        if (status.Listener is not null)
            notices.Add(status.Listener);
        if (status.RestartNeeded)
            notices.Add("config.yaml changed since the service started: run `tacit restart` to apply.");
        if (status.RestartProblem is not null)
            notices.Add(status.RestartProblem);
        if (notices.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Notices:")).Append('\n');
            foreach (var notice in notices)
            {
                text.Append("  ");
                if (style.Interactive)
                    text.Append(style.WarnIcon).Append(' ');
                text.Append(style.Yellow(notice)).Append('\n');
            }
        }

        return text.ToString();
    }

    private static string FormatIndexLine(ContextStatus ctx, bool hasEmbedding, TerminalStyle style)
    {
        if (!style.Interactive || ctx.TotalChunks <= 0)
        {
            var plain = $"{ctx.EmbeddedChunks}/{ctx.TotalChunks} chunks embedded";
            if (hasEmbedding && ctx.TotalChunks > ctx.EmbeddedChunks)
                plain += $" ({ctx.TotalChunks - ctx.EmbeddedChunks} pending)";
            return plain;
        }

        var bar = style.ProgressBar(ctx.EmbeddedChunks, ctx.TotalChunks);
        var counts = $"{ctx.EmbeddedChunks}/{ctx.TotalChunks} chunks embedded";
        var pending = hasEmbedding && ctx.TotalChunks > ctx.EmbeddedChunks
            ? " " + style.Dim($"({ctx.TotalChunks - ctx.EmbeddedChunks} pending)")
            : "";
        return $"{bar}  {counts}{pending}";
    }

    private static void AppendModelLine(StringBuilder text, string role, string pad, Core.Service.ModelStatus? model, TerminalStyle style)
    {
        text.Append("  ");
        if (style.Interactive)
            text.Append(model is null ? style.WarnIcon : style.OkIcon).Append(' ');
        text.Append(style.Accent(role)).Append(pad).Append(ModelLine(model, style)).Append('\n');
    }

    private static (string Summary, string? ErrorLine) FormatClientCapture(
        ClientStatus client, int scanMinutes, TerminalStyle style, DateTimeOffset now)
    {
        if (!client.Captured)
        {
            var summary = style.Dim("sessions not captured");
            return (style.Interactive ? $"{style.IdleIcon} {summary}" : summary, null);
        }

        var run = client.Capture;
        if (run?.LastError is { Length: > 0 } lastError)
        {
            var runRel = RelativeTime(run.LastRunAt, now);
            var okRel = RelativeTime(run.LastOkAt, now);
            var detail = (runRel, okRel) switch
            {
                ({ } r, { } o) => $"{r}; last ok {o}",
                ({ } r, null) => r,
                (null, { } o) => $"last ok {o}",
                _ => null,
            };
            var summary = style.Red(detail is null ? "capture failed" : $"capture failed ({detail})");
            return (style.Interactive ? $"{style.FailIcon} {summary}" : summary, $"{style.Red("error:")} {lastError}");
        }

        if (run?.LastOkAt is { Length: > 0 })
        {
            var okRel = RelativeTime(run.LastOkAt, now) ?? "just now";
            var newRel = RelativeTime(run.LastCapturedAt, now);
            var detail = newRel is not null ? $"ok {okRel}, last new {newRel}" : $"ok {okRel}, no new yet";
            if (scanMinutes == 0)
                detail += "; auto-scan off";
            var summary = style.Green($"captured ({detail})");
            return (style.Interactive ? $"{style.OkIcon} {summary}" : summary, null);
        }

        var idle = style.Dim(scanMinutes == 0 ? "captured (auto-scan off)" : "captured (not scanned yet)");
        return (style.Interactive ? $"{style.IdleIcon} {idle}" : idle, null);
    }

    private static string? RelativeTime(string? iso, DateTimeOffset now)
    {
        if (iso is null || !DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return null;
        var elapsed = now - parsed;
        if (elapsed < TimeSpan.FromMinutes(1))
            return "just now";
        if (elapsed < TimeSpan.FromHours(1))
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes}m ago");
        if (elapsed < TimeSpan.FromDays(1))
            return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalHours}h ago");
        return string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalDays}d ago");
    }

    private static string ModelLine(Core.Service.ModelStatus? model, TerminalStyle style) => model is null
        ? style.Yellow("not configured; set in config.yaml (raw find still works)")
        : $"{model.Model} at {model.Url} " + style.Dim("(" + model.Key switch
        {
            null => "no API key",
            SecretSource.Environment => "API key from the environment",
            _ => "API key from config.yaml",
        } + ")");

    private static string FormatRepoLine(RepoStatus repo, TerminalStyle style, bool showPulled, string indent = "")
    {
        var stateText = repo.State.ToString().ToLowerInvariant();
        var styledState = repo.State switch
        {
            RepoState.Synced or RepoState.Local => style.Green(stateText),
            RepoState.Paused => style.Red(stateText),
            _ => style.Yellow(stateText),
        };
        var line = new StringBuilder();
        line.Append(indent);
        if (style.Interactive)
        {
            var icon = repo.State switch
            {
                RepoState.Synced or RepoState.Local => style.OkIcon,
                RepoState.Paused => style.FailIcon,
                _ => style.WarnIcon,
            };
            line.Append(icon).Append(' ');
        }

        line.Append(style.Accent(repo.Repo))
            .Append(style.Dim($" ({repo.Path})"))
            .Append(": ")
            .Append(styledState);
        if (showPulled && repo.Pulled)
            line.Append(", pulled");
        if (repo.Ahead > 0)
            line.Append($", {repo.Ahead} commit{(repo.Ahead == 1 ? "" : "s")} to push");
        if (repo.Message is not null)
        {
            if (style.Interactive)
                line.Append('\n').Append(indent).Append("  ").Append(style.Dim(style.Branch)).Append(' ').Append(repo.Message);
            else
                line.Append(". ").Append(repo.Message);
        }
        return line.ToString();
    }

    /// <summary>
    /// Send one fixed request to each configured model in config.yaml and report its latency. Needs no running service.
    /// Exit code 1 when a model is not configured, fails, or config.yaml does not load.
    /// </summary>
    /// <param name="role">Optional model role to probe: embedding or decision.</param>
    /// <param name="json">Print machine-readable JSON.</param>
    [Command("probe")]
    public Task<int> Probe([Argument] string? role = null, bool json = false, CancellationToken cancellationToken = default) => run.Execute(async () =>
    {
        ModelRole? only = role switch
        {
            null => null,
            _ when role.Equals("embedding", StringComparison.OrdinalIgnoreCase) => ModelRole.Embedding,
            _ when role.Equals("decision", StringComparison.OrdinalIgnoreCase) => ModelRole.Decision,
            _ => throw new UsageException($"Invalid model role '{role}'. Valid values: embedding, decision."),
        };
        var settings = SettingsLoader.Load(run.Options);
        var label = only is null ? "Probing models..." : $"Probing {ModelRoles.Name(only.Value)} model...";
        var results = await run.SpinAsync(label, json, () => ModelProbe.RunAsync(settings, only, run.Options.Time, cancellationToken));
        if (json)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(new ProbeReply(results), TacitApi.Json.For<ProbeReply>()));
        }
        else if (Console.OutStyle.Interactive)
        {
            Console.Out.WriteLine(FormatProbeTable(results, Console.OutStyle));
        }
        else
        {
            var style = Console.OutStyle;
            foreach (var result in results)
                Console.Out.WriteLine(ProbeLine(result, style));
        }
        return results.All(result => result.Outcome == ProbeOutcome.Succeeded) ? 0 : 1;
    });

    private static string FormatProbeTable(IReadOnlyList<ProbeResult> results, TerminalStyle style)
    {
        TableColumn[] columns = [new("ROLE"), new("MODEL"), new("STATUS")];
        var rows = new List<TableRow>(results.Count);
        foreach (var result in results)
        {
            var name = ModelRoles.Name(result.Role);
            var elapsed = result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
            var modelCell = result.Model is { Length: > 0 } model
                ? new TableCell(model)
                : new TableCell("-", style.Dim);

            if (result.Outcome == ProbeOutcome.Succeeded)
            {
                rows.Add(new TableRow([
                    TableCell.Styled($"{style.OkIcon} {style.Accent(name)}"),
                    modelCell,
                    new($"ok in {elapsed} ms", style.Green),
                ]));
                continue;
            }

            if (result.Outcome == ProbeOutcome.NotConfigured)
            {
                rows.Add(new TableRow([
                    TableCell.Styled($"{style.WarnIcon} {style.Accent(name)}"),
                    modelCell,
                    new("not configured", style.Yellow),
                ]));
                continue;
            }

            var reason = ProbeReason(result);
            var body = string.IsNullOrWhiteSpace(result.ResponseBody)
                ? null
                : $"  {style.Dim(style.Branch)} {style.Dim(result.ResponseBody.Trim().ReplaceLineEndings(" "))}";
            rows.Add(new TableRow([
                TableCell.Styled($"{style.FailIcon} {style.Accent(name)}"),
                modelCell,
                new($"failed after {elapsed} ms ({reason})", style.Red),
            ], body));
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        return text.ToString().TrimEnd();
    }

    private static string ProbeLine(ProbeResult result, TerminalStyle style)
    {
        var name = ModelRoles.Name(result.Role);
        var prefix = result.Model is { Length: > 0 } model
            ? $"{style.Accent(name)} {style.Dim($"({model})")}:"
            : $"{style.Accent(name)}:";
        var elapsed = result.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture);
        if (result.Outcome == ProbeOutcome.Succeeded)
            return $"{prefix} {style.Green($"ok in {elapsed} ms")}";
        if (result.Outcome == ProbeOutcome.NotConfigured)
            return $"{prefix} {style.Yellow("not configured")}";
        var reason = ProbeReason(result);
        var tail = string.IsNullOrWhiteSpace(result.ResponseBody) ? "" : $": {result.ResponseBody.Trim()}";
        return $"{prefix} {style.Red($"failed after {elapsed} ms ({reason})")}{tail}";
    }

    private static string ProbeReason(ProbeResult result) => result.Failure switch
    {
        ProbeFailure.HttpStatus => $"HTTP {result.StatusCode}",
        ProbeFailure.WrongFormat => "the answer is not in the expected format",
        ProbeFailure.Timeout => "no answer in time",
        _ => "could not connect",
    };
}
