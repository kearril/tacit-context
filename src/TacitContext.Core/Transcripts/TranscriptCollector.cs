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
    TimeSpan? pluginTimeout = null,
    SecretRedactor? redactor = null)
{
    public const string ProtocolVersion = "1.1";
    public static readonly TimeSpan DefaultPluginTimeout = TimeSpan.FromSeconds(60);

    private const int MaxStatusErrorChars = 240;
    private const string RedactionFailureMessage = "Capture redaction failed; this client will retry on the next scan.";
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly CaptureMarks _marks = new(stateDirectory);
    private readonly TimeSpan _pluginTimeout = pluginTimeout ?? DefaultPluginTimeout;
    private readonly SecretRedactor _redactor = redactor ?? SecretRedactor.Default;

    public CaptureMarks Marks => _marks;

    public async Task<TranscriptScan> ScanAsync(
        IReadOnlyList<TranscriptSource> sources, bool dryRun, CancellationToken cancellationToken, bool force = false, bool rescan = false)
    {
        var results = new List<ClientScanResult>(sources.Count);
        var stagedWrites = new Dictionary<string, string>(StringComparer.Ordinal);
        var pendingMarks = new List<(string Client, List<CaptureMarkUpdate> Updates)>();
        var immediateRuns = new List<CaptureRunUpdate>();
        var committedRuns = new List<CaptureRunUpdate>();

        var plans = new List<ClientPlan>(sources.Count);
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            plans.Add(await CaptureClientAsync(source, force, rescan, cancellationToken));
        }

        var allFields = new List<string>();
        foreach (var plan in plans)
        {
            plan.FieldBase = allFields.Count;
            allFields.AddRange(plan.Fields);
        }

        RedactionResult? redacted = null;
        string? redactionError = null;
        try
        {
            redacted = _redactor.Redact(allFields, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Capture redaction failed ({ErrorType}).", exception.GetType().Name);
            redactionError = RedactionFailureMessage;
        }

        foreach (var plan in plans)
        {
            var outcome = CompleteClient(plan, redacted, redactionError, stagedWrites);
            results.Add(outcome.Result);
            if (outcome.Marks is { Count: > 0 } updates)
                pendingMarks.Add((plan.Source.Client, updates));

            var runUpdate = new CaptureRunUpdate(
                plan.Source.Client,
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

    private async Task<ClientPlan> CaptureClientAsync(
        TranscriptSource source,
        bool force,
        bool rescan,
        CancellationToken cancellationToken)
    {
        var existingMarks = _marks.ReadClient(source.Client);
        var knownForPlugin = rescan
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : existingMarks.ToDictionary(pair => pair.Key, pair => pair.Value.Cursor, StringComparer.Ordinal);
        var payload = BuildRequestJson(source, force, knownForPlugin);

        var run = await RunPluginAsync(source, payload, cancellationToken);
        var completedAt = Iso(time.GetUtcNow());
        if (run.Failure is { } failure)
        {
            return new ClientPlan
            {
                Source = source,
                CompletedAt = completedAt,
                ExistingMarks = existingMarks,
                Failure = failure,
                Fields = [run.RawStderr, failure.RawDetail],
            };
        }

        // Only reached on exit code 0: parse NDJSON events into raw text fields for the run-wide redaction batch.
        var fields = new List<string>();
        var pending = new List<PendingEvent>();
        var waiting = 0;
        var hasStderr = run.RawStderr.Length > 0;
        if (hasStderr)
            fields.Add(run.RawStderr);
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

                        pending.Add(new PendingSkipEvent(skipKey, skipCursor));
                        break;

                    case "session":
                        ParseSessionEvent(source, root, lineNumber, fallbackTs, fields, pending);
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

        return new ClientPlan
        {
            Source = source,
            CompletedAt = completedAt,
            ExistingMarks = existingMarks,
            Fields = fields,
            Pending = pending,
            Waiting = waiting,
            HasStderr = hasStderr,
        };
    }

    private (ClientScanResult Result, List<CaptureMarkUpdate>? Marks, bool HasFileWrites, string CompletedAt) CompleteClient(
        ClientPlan plan,
        RedactionResult? redacted,
        string? redactionError,
        Dictionary<string, string> stagedWrites)
    {
        if (redactionError is not null || redacted is null)
            return (new ClientScanResult(plan.Source.Client, 0, 0, 0, 0, 0, redactionError ?? RedactionFailureMessage), null, false, plan.CompletedAt);

        var clientTexts = new string[plan.Fields.Count];
        var clientCounts = new int[plan.Fields.Count];
        for (var i = 0; i < plan.Fields.Count; i++)
        {
            clientTexts[i] = redacted.Texts[plan.FieldBase + i];
            clientCounts[i] = redacted.Counts[plan.FieldBase + i];
        }
        var clientRedacted = new RedactionResult(clientTexts, clientCounts);

        if (plan.Failure is { } failure)
        {
            var stderr = clientTexts.Length > 0 ? clientTexts[0].Trim() : "";
            var detail = clientTexts.Length > 1 ? clientTexts[1] : "";
            if (stderr.Length > 0)
                logger.LogWarning("Capture plugin for {Client} wrote stderr: {Stderr}", plan.Source.Client, stderr);
            var error = FormatRunErrorCore(failure.EmptyMessage, failure.Prefix, CollapseWhitespace().Replace(detail, " ").Trim());
            logger.LogWarning("Capture plugin for {Client} failed: {Error}", plan.Source.Client, error);
            return (new ClientScanResult(plan.Source.Client, 0, 0, 0, 0, clientRedacted.Total, error), null, false, plan.CompletedAt);
        }

        if (plan.HasStderr && clientRedacted.Texts[0].Trim() is { Length: > 0 } redactedStderr)
            logger.LogInformation("Capture plugin for {Client} stderr: {Stderr}", plan.Source.Client, redactedStderr);

        var clientWrites = new Dictionary<string, string>(StringComparer.Ordinal);
        var markUpdates = new List<CaptureMarkUpdate>();
        int added = 0, updated = 0, skipped = 0;
        foreach (var pendingEvent in plan.Pending)
        {
            switch (pendingEvent)
            {
                case PendingSkipEvent skip:
                    skipped++;
                    markUpdates.Add(new CaptureMarkUpdate(skip.Key, skip.Cursor, Output: null, PreserveExistingOutput: true));
                    plan.ExistingMarks[skip.Key] = (skip.Cursor, plan.ExistingMarks.TryGetValue(skip.Key, out var prior) ? prior.Output : "");
                    break;

                case PendingSessionEvent session:
                    ProcessRedactedSession(
                        session.Session, plan.Source, clientRedacted, plan.ExistingMarks, clientWrites, markUpdates,
                        ref added, ref updated);
                    break;
            }
        }

        foreach (var (path, content) in clientWrites)
            stagedWrites[path] = content;

        return (new ClientScanResult(plan.Source.Client, added, updated, plan.Waiting, skipped, clientRedacted.Total), markUpdates, clientWrites.Count > 0, plan.CompletedAt);
    }

    private void ParseSessionEvent(
        TranscriptSource source,
        JsonElement root,
        int lineNumber,
        string fallbackTs,
        List<string> fields,
        List<PendingEvent> pending)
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

        var rawEntries = new List<(string Ts, string Role, string Text)>();
        var lastTs = fallbackTs;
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
                rawEntries.Add((ts, role, rawText));
                hasDialogue = true;
            }
            else if (role == "tool")
            {
                var rawSummary = NonBlank(StringOf(item, "summary"));
                if (rawSummary is null)
                    continue;
                rawEntries.Add((ts, "tool", rawSummary));
            }
        }

        if (!hasDialogue)
        {
            pending.Add(new PendingSkipEvent(key, cursor));
            return;
        }

        var entries = new List<RawEntry>(rawEntries.Count);
        foreach (var (ts, role, text) in rawEntries)
        {
            fields.Add(text);
            entries.Add(new RawEntry(ts, role, fields.Count - 1));
        }

        var titleField = -1;
        var cwdField = -1;
        if (root.TryGetProperty("meta", out var metaProp) && metaProp.ValueKind == JsonValueKind.Object)
        {
            if (NonBlank(StringOf(metaProp, "title")) is { } rawTitle)
            {
                titleField = fields.Count;
                fields.Add(rawTitle);
            }
            if (NonBlank(StringOf(metaProp, "cwd")) is { } rawCwd)
            {
                cwdField = fields.Count;
                fields.Add(TranscriptFiles.ShortenHome(rawCwd));
            }
        }

        pending.Add(new PendingSessionEvent(new RawSession(key, id, cursor, entries, titleField, cwdField)));
    }

    private void ProcessRedactedSession(
        RawSession session,
        TranscriptSource source,
        RedactionResult redacted,
        Dictionary<string, (string Cursor, string Output)> existingMarks,
        Dictionary<string, string> clientWrites,
        List<CaptureMarkUpdate> markUpdates,
        ref int added,
        ref int updated)
    {
        var entries = new List<TranscriptEntry>();
        foreach (var entry in session.Entries)
        {
            var masked = redacted.Texts[entry.Field];
            if (entry.Role == "tool")
            {
                var cut = TranscriptFiles.Cut(masked);
                if (cut.Length > 0)
                    entries.Add(new TranscriptEntry(entry.Ts, "tool", cut));
            }
            else
            {
                entries.Add(new TranscriptEntry(entry.Ts, entry.Role, masked));
            }
        }

        string? title = null;
        string? cwd = null;
        if (session.TitleField >= 0)
            title = TranscriptFiles.Cut(redacted.Texts[session.TitleField]);
        if (session.CwdField >= 0)
        {
            var singleLine = redacted.Texts[session.CwdField].Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (singleLine.Length > 0)
                cwd = singleLine;
        }

        var output = existingMarks.TryGetValue(session.Key, out var existing) && existing.Output.Length > 0
            ? existing.Output
            : OutputFor(source.Client, session.Id, session.Key, entries[0].Ts, existingMarks);
        var content = Serialize(entries, title, cwd);
        var sha = ContentHash.Of(content);
        var fullPath = Path.Combine(rawPath, output);
        string? existingSha = null;
        if (clientWrites.TryGetValue(fullPath, out var staged))
            existingSha = ContentHash.Of(staged);
        else if (File.Exists(fullPath))
            existingSha = ContentHash.Of(Encoding.UTF8.GetString(TextFile.ReadSharedBytes(fullPath)));

        markUpdates.Add(new CaptureMarkUpdate(session.Key, session.Cursor, output, PreserveExistingOutput: false));
        existingMarks[session.Key] = (session.Cursor, output);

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

    private sealed class ClientPlan
    {
        public required TranscriptSource Source { get; init; }

        public required string CompletedAt { get; init; }

        public required Dictionary<string, (string Cursor, string Output)> ExistingMarks { get; init; }

        public PluginFailure? Failure { get; init; }

        public List<string> Fields { get; init; } = [];

        public List<PendingEvent> Pending { get; init; } = [];

        public int Waiting { get; init; }

        public bool HasStderr { get; init; }

        public int FieldBase { get; set; }
    }

    private abstract record PendingEvent;

    private sealed record PendingSkipEvent(string Key, string Cursor) : PendingEvent;

    private sealed record PendingSessionEvent(RawSession Session) : PendingEvent;

    private sealed record RawEntry(string Ts, string Role, int Field);

    private sealed record RawSession(string Key, string Id, string Cursor, List<RawEntry> Entries, int TitleField, int CwdField);

    private sealed record PluginRun(string Stdout, string RawStderr, PluginFailure? Failure);

    private sealed record PluginFailure(string EmptyMessage, string Prefix, string RawDetail);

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
            var empty = $"Failed to start plugin \"{source.Capture[0]}\".";
            var prefix = $"Failed to start plugin \"{source.Capture[0]}\": ";
            return new PluginRun("", "", new PluginFailure(empty, prefix, exception.Message));
        }

        var rawStderr = result.Stderr.Trim();
        if (result.TimedOut)
        {
            var seconds = (int)Math.Ceiling(_pluginTimeout.TotalSeconds);
            return new PluginRun("", rawStderr, new PluginFailure(
                $"Plugin timed out after {seconds}s.",
                $"Plugin timed out after {seconds}s: ",
                rawStderr));
        }

        if (result.ExitCode != 0)
        {
            return new PluginRun("", rawStderr, new PluginFailure(
                $"Plugin exited with code {result.ExitCode}.",
                $"Plugin exited with code {result.ExitCode}: ",
                rawStderr));
        }

        return new PluginRun(result.Stdout, rawStderr, null);
    }

    internal static string FormatRunError(string emptyMessage, string prefix, string? rawDetail)
    {
        var detail = "";
        if (!string.IsNullOrWhiteSpace(rawDetail))
        {
            var redacted = SecretRedactor.Default.Redact([rawDetail]);
            detail = CollapseWhitespace().Replace(redacted.Texts[0], " ").Trim();
        }

        return FormatRunErrorCore(emptyMessage, prefix, detail);
    }

    private static string FormatRunErrorCore(string emptyMessage, string prefix, string detail)
    {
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
