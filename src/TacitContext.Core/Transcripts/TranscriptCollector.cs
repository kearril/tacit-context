using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TacitContext.Core.Configuration;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Transcripts;

/// <summary>A client whose sessions are captured via an external plugin command.</summary>
internal sealed record TranscriptSource(string Client, IReadOnlyList<string> Capture);

/// <summary>One normalized transcript record written to raw/*.jsonl.</summary>
internal sealed record TranscriptEntry(string Ts, string Role, string Text);

/// <summary>Per-client counts and optional plugin error from one capture run.</summary>
internal sealed record ClientScanResult(
    string Client, int Added, int Updated, int Waiting, int Skipped, int Redactions, string? Error = null);

/// <summary>Aggregate and per-client outcomes from one capture run, or what a dry run would do.</summary>
internal sealed record TranscriptScan(
    int Added, int Updated, int Waiting, int Skipped, int Redactions, IReadOnlyList<ClientScanResult> Clients);

/// <summary>
/// Captures client sessions into raw/&lt;machine&gt;/&lt;client&gt;/&lt;YYYY-MM&gt;/&lt;id&gt;.jsonl by invoking each configured
/// client's capture plugin once per scan (Capture Plugin Protocol v1.1). Tracks watermarks in state/capture.db, applies
/// mandatory redaction and validation in the host, commits git first, and persists watermarks atomically per client.
/// </summary>
internal sealed partial class TranscriptCollector(
    string rawPath,
    string stateDirectory,
    string machine,
    TimeSpan idle,
    TimeProvider time,
    ILogger logger,
    TimeSpan? pluginTimeout = null)
{
    public const string ProtocolVersion = "1.1";
    public static readonly TimeSpan DefaultPluginTimeout = TimeSpan.FromSeconds(60);

    private const int MaxStatusErrorChars = 240;
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly CaptureMarks _marks = new(stateDirectory);
    private readonly TimeSpan _pluginTimeout = pluginTimeout ?? DefaultPluginTimeout;

    public CaptureMarks Marks => _marks;

    public async Task<TranscriptScan> ScanAsync(
        IReadOnlyList<TranscriptSource> sources, bool dryRun, CancellationToken cancellationToken, bool force = false, bool rescan = false)
    {
        var results = new List<ClientScanResult>(sources.Count);
        var stagedWrites = new Dictionary<string, string>(StringComparer.Ordinal);
        var pendingMarks = new List<(string Client, List<CaptureMarkUpdate> Updates)>();
        var immediateRuns = new List<CaptureRunUpdate>();
        var committedRuns = new List<CaptureRunUpdate>();

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await ScanClientAsync(source, force, rescan, stagedWrites, cancellationToken);
            results.Add(outcome.Result);
            if (outcome.Marks is { Count: > 0 } updates)
                pendingMarks.Add((source.Client, updates));

            var runUpdate = new CaptureRunUpdate(
                source.Client,
                outcome.CompletedAt,
                Succeeded: outcome.Result.Error is null,
                Captured: outcome.HasFileWrites,
                Error: outcome.Result.Error);
            if (outcome.Result.Error is not null || !outcome.HasFileWrites)
                immediateRuns.Add(runUpdate);
            else
                committedRuns.Add(runUpdate);
        }

        if (!dryRun)
        {
            try
            {
                foreach (var (fullPath, content) in stagedWrites)
                    TextFile.Write(fullPath, content, hasBom: false);

                // Commit first so a failed commit leaves watermarks behind and the next scan retries cleanly.
                if (stagedWrites.Count > 0)
                    await CommitAsync();

                foreach (var (client, updates) in pendingMarks)
                    _marks.CommitClient(client, updates);
            }
            catch
            {
                // Persist plugin failures and no-write completions even when another client's disk/git commit fails.
                try
                {
                    _marks.RecordRuns(immediateRuns);
                }
                catch (Exception recordError)
                {
                    logger.LogWarning(recordError, "Could not persist capture run status after commit failure.");
                }
                throw;
            }

            if (immediateRuns.Count > 0 || committedRuns.Count > 0)
            {
                var allRuns = new List<CaptureRunUpdate>(immediateRuns.Count + committedRuns.Count);
                allRuns.AddRange(immediateRuns);
                allRuns.AddRange(committedRuns);
                _marks.RecordRuns(allRuns);
            }
        }

        return new TranscriptScan(
            results.Sum(item => item.Added),
            results.Sum(item => item.Updated),
            results.Sum(item => item.Waiting),
            results.Sum(item => item.Skipped),
            results.Sum(item => item.Redactions),
            results);
    }

    private async Task<(ClientScanResult Result, List<CaptureMarkUpdate>? Marks, bool HasFileWrites, string CompletedAt)> ScanClientAsync(
        TranscriptSource source,
        bool force,
        bool rescan,
        Dictionary<string, string> stagedWrites,
        CancellationToken cancellationToken)
    {
        var existingMarks = _marks.ReadClient(source.Client);
        var knownForPlugin = rescan
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : existingMarks.ToDictionary(pair => pair.Key, pair => pair.Value.Cursor, StringComparer.Ordinal);
        var payload = BuildRequestJson(source, force, knownForPlugin);

        var run = await RunPluginAsync(source, payload, cancellationToken);
        var completedAt = Iso(time.GetUtcNow());
        if (run.Stderr.Length > 0)
        {
            if (run.Error is not null)
                logger.LogWarning("Capture plugin for {Client} wrote stderr: {Stderr}", source.Client, run.Stderr);
            else
                logger.LogInformation("Capture plugin for {Client} stderr: {Stderr}", source.Client, run.Stderr);
        }

        if (run.Error is not null)
        {
            logger.LogWarning("Capture plugin for {Client} failed: {Error}", source.Client, run.Error);
            return (new ClientScanResult(source.Client, 0, 0, 0, 0, 0, run.Error), null, false, completedAt);
        }

        // Only reached on exit code 0: parse NDJSON events and stage writes atomically for this client.
        var clientWrites = new Dictionary<string, string>(StringComparer.Ordinal);
        var markUpdates = new List<CaptureMarkUpdate>();
        int added = 0, updated = 0, waiting = 0, skipped = 0, redactions = 0;
        var fallbackTs = completedAt;

        var lineNumber = 0;
        using var reader = new StringReader(run.Stdout);
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    logger.LogWarning("Ignored line {Line} from {Client} capture plugin: not a JSON object.", lineNumber, source.Client);
                    continue;
                }

                var type = StringOf(root, "type");
                switch (type)
                {
                    case "waiting":
                        if (root.TryGetProperty("count", out var countProp) && countProp.ValueKind == JsonValueKind.Number
                            && countProp.TryGetInt32(out var count) && count >= 0)
                            waiting += count;
                        else
                            logger.LogWarning("Ignored invalid waiting event at line {Line} from {Client} capture plugin.", lineNumber, source.Client);
                        break;

                    case "skip":
                        var skipKey = NonBlank(StringOf(root, "key"));
                        var skipCursor = StringOf(root, "cursor");
                        if (skipKey is null || skipCursor is null)
                        {
                            logger.LogWarning("Ignored invalid skip event at line {Line} from {Client} capture plugin.", lineNumber, source.Client);
                            break;
                        }

                        skipped++;
                        markUpdates.Add(new CaptureMarkUpdate(skipKey, skipCursor, Output: null, PreserveExistingOutput: true));
                        existingMarks[skipKey] = (skipCursor, existingMarks.TryGetValue(skipKey, out var priorSkip) ? priorSkip.Output : "");
                        break;

                    case "session":
                        ProcessSessionEvent(
                            source, root, lineNumber, fallbackTs, existingMarks, clientWrites, markUpdates,
                            ref added, ref updated, ref skipped, ref redactions);
                        break;

                    default:
                        logger.LogWarning("Ignored unknown event type {Type} at line {Line} from {Client} capture plugin.", type ?? "(missing)", lineNumber, source.Client);
                        break;
                }
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                logger.LogWarning("Ignored unreadable JSON line {Line} from {Client} capture plugin.", lineNumber, source.Client);
            }
        }

        foreach (var (path, content) in clientWrites)
            stagedWrites[path] = content;

        return (new ClientScanResult(source.Client, added, updated, waiting, skipped, redactions), markUpdates, clientWrites.Count > 0, completedAt);
    }

    private void ProcessSessionEvent(
        TranscriptSource source,
        JsonElement root,
        int lineNumber,
        string fallbackTs,
        Dictionary<string, (string Cursor, string Output)> existingMarks,
        Dictionary<string, string> clientWrites,
        List<CaptureMarkUpdate> markUpdates,
        ref int added,
        ref int updated,
        ref int skipped,
        ref int redactions)
    {
        var key = NonBlank(StringOf(root, "key"));
        var id = StringOf(root, "id");
        var cursor = StringOf(root, "cursor");
        if (key is null || cursor is null || id is null || !SafeId().IsMatch(id))
        {
            logger.LogWarning("Skipped session at line {Line} from {Client} capture plugin: invalid key, id or cursor.", lineNumber, source.Client);
            return;
        }

        if (!root.TryGetProperty("entries", out var entriesProp) || entriesProp.ValueKind != JsonValueKind.Array)
        {
            logger.LogWarning("Skipped session {Key} at line {Line} from {Client} capture plugin: missing entries array.", key, lineNumber, source.Client);
            return;
        }

        var entries = new List<TranscriptEntry>();
        var lastTs = fallbackTs;
        var hits = 0;
        var hasDialogue = false;

        foreach (var item in entriesProp.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;
            var role = StringOf(item, "role");
            var ts = NormalizeTimestamp(StringOf(item, "ts")) ?? lastTs;
            lastTs = ts;

            if (role is "user" or "assistant")
            {
                var rawText = NonBlank(StringOf(item, "text"));
                if (rawText is null)
                    continue;
                var masked = Redaction.Apply(rawText.Trim(), ref hits);
                entries.Add(new TranscriptEntry(ts, role, masked));
                hasDialogue = true;
            }
            else if (role == "tool")
            {
                var rawSummary = NonBlank(StringOf(item, "summary"));
                if (rawSummary is null)
                    continue;
                var masked = Redaction.Apply(rawSummary, ref hits);
                var cut = TranscriptFiles.Cut(masked);
                if (cut.Length > 0)
                    entries.Add(new TranscriptEntry(ts, "tool", cut));
            }
        }

        if (!hasDialogue)
        {
            skipped++;
            markUpdates.Add(new CaptureMarkUpdate(key, cursor, Output: null, PreserveExistingOutput: true));
            existingMarks[key] = (cursor, existingMarks.TryGetValue(key, out var prior) ? prior.Output : "");
            return;
        }

        string? title = null;
        string? cwd = null;
        if (root.TryGetProperty("meta", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
        {
            if (NonBlank(StringOf(metaProp, "title")) is { } rawTitle)
                title = TranscriptFiles.Cut(Redaction.Apply(rawTitle, ref hits));
            if (NonBlank(StringOf(metaProp, "cwd")) is { } rawCwd)
            {
                var shortened = TranscriptFiles.ShortenHome(rawCwd);
                var maskedCwd = Redaction.Apply(shortened, ref hits);
                var singleLine = maskedCwd.Replace('\r', ' ').Replace('\n', ' ').Trim();
                if (singleLine.Length > 0)
                    cwd = singleLine;
            }
        }

        var output = existingMarks.TryGetValue(key, out var existing) && existing.Output.Length > 0
            ? existing.Output
            : OutputFor(source.Client, id, key, entries[0].Ts, existingMarks);
        var content = Serialize(entries, title, cwd);
        var sha = ContentHash.Of(content);
        var fullPath = Path.Combine(rawPath, output);
        string? existingSha = null;
        if (clientWrites.TryGetValue(fullPath, out var staged))
            existingSha = ContentHash.Of(staged);
        else if (File.Exists(fullPath))
            existingSha = ContentHash.Of(Encoding.UTF8.GetString(TextFile.ReadSharedBytes(fullPath)));

        markUpdates.Add(new CaptureMarkUpdate(key, cursor, output, PreserveExistingOutput: false));
        existingMarks[key] = (cursor, output);

        redactions += hits;
        if (existingSha == sha)
            return;

        if (existingSha is null)
            added++;
        else
            updated++;
        clientWrites[fullPath] = content;
    }

    private string OutputFor(
        string client,
        string id,
        string key,
        string firstTs,
        Dictionary<string, (string Cursor, string Output)> existingMarks)
    {
        var folder = $"{machine}/{client}/{firstTs[..7]}";
        var candidate = $"{folder}/{id}.jsonl";
        // Collision is checked strictly against other keys of the same client in capture_marks, never File.Exists,
        // so rebuilding capture.db over existing raw archives does not duplicate files with hash suffixes.
        var collided = existingMarks.Any(other => !string.Equals(other.Key, key, StringComparison.Ordinal) && other.Value.Output == candidate);
        return collided ? $"{folder}/{id}-{ContentHash.Of(key)[..8]}.jsonl" : candidate;
    }

    private sealed record PluginRun(string Stdout, string Stderr, string? Error);

    private async Task<PluginRun> RunPluginAsync(TranscriptSource source, string stdinJson, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = source.Capture[0],
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        for (var i = 1; i < source.Capture.Count; i++)
            psi.ArgumentList.Add(source.Capture[i]);
        if (!psi.Environment.ContainsKey("PYTHONUTF8"))
            psi.Environment["PYTHONUTF8"] = "1";

        SubprocessResult result;
        try
        {
            result = await Subprocess.RunAsync(psi, stdinJson, _pluginTimeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var message = FormatRunError(
                $"Failed to start plugin \"{source.Capture[0]}\".",
                $"Failed to start plugin \"{source.Capture[0]}\": ",
                exception.Message);
            return new PluginRun("", "", message);
        }

        var rawStderr = result.Stderr.Trim();
        var stderrHits = 0;
        var stderr = rawStderr.Length > 0 ? Redaction.Apply(rawStderr, ref stderrHits) : "";
        if (result.TimedOut)
        {
            var seconds = (int)Math.Ceiling(_pluginTimeout.TotalSeconds);
            var message = FormatRunError(
                $"Plugin timed out after {seconds}s.",
                $"Plugin timed out after {seconds}s: ",
                stderr);
            return new PluginRun("", stderr, message);
        }

        if (result.ExitCode != 0)
        {
            var message = FormatRunError(
                $"Plugin exited with code {result.ExitCode}.",
                $"Plugin exited with code {result.ExitCode}: ",
                stderr);
            return new PluginRun("", stderr, message);
        }

        return new PluginRun(result.Stdout, stderr, null);
    }

    internal static string FormatRunError(string emptyMessage, string prefix, string? rawDetail)
    {
        var detail = "";
        if (!string.IsNullOrWhiteSpace(rawDetail))
        {
            var hits = 0;
            detail = CollapseWhitespace().Replace(Redaction.Apply(rawDetail, ref hits), " ").Trim();
        }

        if (detail.Length == 0)
            return TruncateHead(emptyMessage, MaxStatusErrorChars);

        var budget = MaxStatusErrorChars - prefix.Length;
        if (budget <= 1)
            return TruncateHead(prefix, MaxStatusErrorChars);
        if (detail.Length <= budget)
            return prefix + detail;

        var start = detail.Length - (budget - 1);
        if (char.IsLowSurrogate(detail[start]))
            start++;
        return prefix + "…" + detail[start..];
    }

    private static string TruncateHead(string text, int maxChars)
    {
        if (text.Length <= maxChars)
            return text;
        var cut = maxChars - 1;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut] + "…";
    }

    private string BuildRequestJson(TranscriptSource source, bool force, Dictionary<string, string> known)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("version", ProtocolVersion);
            writer.WriteString("client", source.Client);
            writer.WriteString("machine", machine);
            writer.WriteNumber("idleMinutes", (int)Math.Max(1, Math.Round(idle.TotalMinutes)));
            writer.WriteBoolean("force", force);
            writer.WriteStartObject("known");
            foreach (var (key, cursor) in known)
                writer.WriteString(key, cursor);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    // Stages the machine's whole folder, so files left uncommitted by a failed run are committed by the next one.
    private async Task CommitAsync()
    {
        var git = new GitCli(rawPath);
        if (!git.IsRepositoryRoot() || !Directory.Exists(Path.Combine(rawPath, machine)))
            return;
        await git.RunAsync(CancellationToken.None, "add", "-A", "--", machine);
        if ((await git.TryRunAsync(CancellationToken.None, "diff", "--cached", "--quiet", "--", machine)).ExitCode == 0)
            return;
        await git.RunAsync(CancellationToken.None, "commit", "--quiet", "-m", $"raw: capture sessions on {machine}", "--", machine);
    }

    private static string Serialize(IReadOnlyList<TranscriptEntry> entries, string? title, string? cwd)
    {
        using var buffer = new MemoryStream();
        if (title is { Length: > 0 } || cwd is { Length: > 0 })
        {
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("ts", entries[0].Ts);
                writer.WriteString("role", "meta");
                if (title is { Length: > 0 })
                    writer.WriteString("title", title);
                if (cwd is { Length: > 0 })
                    writer.WriteString("cwd", cwd);
                writer.WriteEndObject();
            }

            buffer.WriteByte((byte)'\n');
        }

        foreach (var entry in entries)
        {
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("ts", entry.Ts);
                writer.WriteString("role", entry.Role);
                writer.WriteString(entry.Role == "tool" ? "summary" : "text", entry.Text);
                writer.WriteEndObject();
            }

            buffer.WriteByte((byte)'\n');
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static string Iso(DateTimeOffset time) =>
        time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string? NormalizeTimestamp(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? Iso(parsed)
            : null;

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? StringOf(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]*$")]
    public static partial Regex SafeId();

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWhitespace();
}
