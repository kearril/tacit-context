using TacitContext.Core.Decisions;
using TacitContext.Core.Documents;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Writing;

internal enum WriteStatus
{
    Written,

    /// <summary>The request cannot be done as asked: bad input, a missing or existing target, a secret, a broken file.</summary>
    Refused,
}

internal sealed record WriteResult(WriteStatus Status, string Message)
{
    public static WriteResult Done(string message) => new(WriteStatus.Written, message);

    public static WriteResult Refuse(string message) => new(WriteStatus.Refused, message);
}

internal sealed record WorkstreamInput(
    string Name,
    string? Status = null,
    string? Summary = null,
    string? Background = null,
    string? Conventions = null,
    string? State = null,
    string? Log = null,
    bool ConfirmNoSecret = false);

/// <summary>
/// One write as the main session asked it. Writes are recorded so that, when a pull conflicts with commits not yet
/// pushed, the commits can be dropped and the writes done again on top of the remote.
/// </summary>
internal sealed record WriteOp(
    string Kind,
    WorkstreamInput? Workstream = null,
    string? Name = null,
    string? Section = null,
    string? Content = null,
    string? Summary = null,
    string? Status = null,
    bool ConfirmNoSecret = false,
    DateOnly? Date = null,
    string? Id = null)
{
    /// <summary>Git commit trailer carrying <see cref="Id"/> so rebase or amend never triggers a duplicate replay.</summary>
    public const string Trailer = "Tacit-Op";

    public const string WorkstreamNew = "ws-new";
    public const string WorkstreamUpdate = "ws-update";

    // Retired write kinds kept for skipping/replaying old journal entries and rendering historical activity commits.
    public const string PageNew = "page-new";
    public const string PageUpdate = "page-update";
    public const string PageCorroborate = "page-corroborate";
    public const string PageSupersede = "page-supersede";
    public const string WorkstreamSet = "ws-set";
    public const string WorkstreamLog = "ws-log";
    public const string WorkstreamStatus = "ws-status";
    public const string RuleAdd = "rule-add";
    public const string ReviewApprove = "review-approve";
    public const string ReviewReject = "review-reject";
}

/// <summary>
/// What the service does around each write: <see cref="AroundAsync"/> runs the write under the sync lock of context/,
/// after a pull (a failed pull must not stop the write), so no sync or replay interleaves with it;
/// <see cref="Committed"/> learns the commit of a written op, to queue it for push and replay.
/// </summary>
internal sealed record WriteHooks(Func<Func<Task<WriteResult>>, CancellationToken, Task<WriteResult>> AroundAsync, Action<WriteOp> Committed);

/// <summary>
/// The v2 writes of the main session to context/: workstreams. Each write is checked for secrets and lands as one commit.
/// Nothing here deletes a file or rewrites what the user did not ask for; a file the parser reports problems in is
/// refused rather than re-rendered.
/// </summary>
internal sealed class ContextWrites(string contextPath, string machine, TimeProvider time, WriteHooks? hooks = null)
{
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Set under the lock by the write being run: its op id and resulting commit.
    private string? _currentOpId;
    private string? _lastCommit;

    /// <summary>Creates a new active workstream from the template, filling any provided sections in one commit.</summary>
    public Task<WriteResult> NewWorkstreamAsync(WorkstreamInput input, CancellationToken cancellationToken) =>
        RunAsync(new WriteOp(WriteOp.WorkstreamNew, Workstream: input), cancellationToken);

    /// <summary>Updates an existing workstream's status, summary, sections, and/or rolling log in one commit.</summary>
    public Task<WriteResult> UpdateWorkstreamAsync(WorkstreamInput input, CancellationToken cancellationToken) =>
        RunAsync(new WriteOp(WriteOp.WorkstreamUpdate, Workstream: input), cancellationToken);

    /// <summary>
    /// Does a recorded write again after its commit was dropped, with the secret check, and dated as first written.
    /// Returns the new commit, or null when the write no longer applies or changed nothing. Only for the context sync,
    /// which holds the lock every write runs under.
    /// </summary>
    public async Task<(WriteResult Result, string? Commit)> ReplayAsync(WriteOp op, CancellationToken cancellationToken)
    {
        if (op.Kind is WriteOp.RuleAdd or WriteOp.ReviewApprove or WriteOp.ReviewReject
            or WriteOp.PageNew or WriteOp.PageUpdate or WriteOp.PageCorroborate or WriteOp.PageSupersede)
            return (WriteResult.Done($"Skipped retired write: {op.Kind}."), null);

        _currentOpId = op.Id;
        _lastCommit = null;
        try
        {
            var result = await DispatchAsync(op, cancellationToken);
            return (result, result.Status == WriteStatus.Written ? _lastCommit : null);
        }
        finally
        {
            _currentOpId = null;
        }
    }

    private async Task<WriteResult> RunAsync(WriteOp op, CancellationToken cancellationToken)
    {
        op = op with { Id = op.Id ?? Guid.NewGuid().ToString("N"), Date = Today };
        async Task<WriteResult> Write()
        {
            _currentOpId = op.Id;
            _lastCommit = null;
            try
            {
                var result = await DispatchAsync(op, cancellationToken);
                if (result.Status == WriteStatus.Written && _lastCommit is not null)
                    hooks?.Committed(op);
                return result;
            }
            finally
            {
                _currentOpId = null;
            }
        }

        if (hooks is not null)
            return await hooks.AroundAsync(Write, cancellationToken);

        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await Write();
        }
        finally
        {
            _lock.Release();
        }
    }

    private Task<WriteResult> DispatchAsync(WriteOp op, CancellationToken cancellationToken) => op.Kind switch
    {
        WriteOp.WorkstreamNew when op.Workstream is { } ws => DoNewWorkstreamAsync(ws, cancellationToken),
        WriteOp.WorkstreamUpdate when op.Workstream is { } ws => DoUpdateWorkstreamAsync(ws, op.Date ?? Today, cancellationToken),
        WriteOp.WorkstreamSet when op.Name is not null => DoLegacySetWorkstreamAsync(op, cancellationToken),
        WriteOp.WorkstreamLog when op.Name is not null => DoLegacyLogWorkstreamAsync(op, cancellationToken),
        WriteOp.WorkstreamStatus when op.Name is not null => DoLegacyWorkstreamStatusAsync(op, cancellationToken),
        _ => Task.FromResult(WriteResult.Refuse($"Not a write: {op.Kind}.")),
    };

    private DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    private string WorkstreamPath(string name) => Path.Combine(contextPath, "workstreams", name + ".md");

    private async Task<WriteResult> DoNewWorkstreamAsync(WorkstreamInput input, CancellationToken cancellationToken)
    {
        if (!Markdown.IsSlug(input.Name))
            return WriteResult.Refuse($"\"{input.Name}\" is not a workstream name: use a-z, 0-9 and '-'.");
        if (File.Exists(WorkstreamPath(input.Name)))
            return WriteResult.Refuse($"Workstream {input.Name} exists. Use ws update instead.");
        if (string.IsNullOrWhiteSpace(input.Summary))
            return WriteResult.Refuse("A new workstream needs a summary.");
        if (IsMultiline(input.Summary))
            return WriteResult.Refuse("A summary is one line.");
        if (Secrets(input) is { } secret)
            return secret;

        var body = MarkdownEdit.Body(WorkstreamEdit.Skeleton());
        if (input.Background is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.BackgroundSection, input.Background);
        if (input.Conventions is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.ConventionsSection, input.Conventions);
        if (input.State is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.StateSection, input.State);

        var text = WorkstreamEdit.Compose("active", input.Summary.Trim(), body);
        var note = await WriteAsync([(WorkstreamPath(input.Name), text)], $"ws: new {input.Name}", cancellationToken);
        return WriteResult.Done($"Created workstream {input.Name}.{note}");
    }

    private async Task<WriteResult> DoUpdateWorkstreamAsync(WorkstreamInput input, DateOnly day, CancellationToken cancellationToken)
    {
        if (!Markdown.IsSlug(input.Name))
            return WriteResult.Refuse($"\"{input.Name}\" is not a workstream name: use a-z, 0-9 and '-'.");
        if (input.Status is null && input.Summary is null && input.Background is null && input.Conventions is null && input.State is null && input.Log is null)
            return WriteResult.Refuse("Nothing to update: pass at least one of status, summary, background, conventions, state or log.");
        if (input.Status is not null && !WorkstreamText.Statuses.Contains(input.Status))
            return WriteResult.Refuse($"Status must be one of {string.Join(", ", WorkstreamText.Statuses)}.");
        if (input.Summary is not null)
        {
            if (IsMultiline(input.Summary))
                return WriteResult.Refuse("A summary is one line.");
            if (string.IsNullOrWhiteSpace(input.Summary))
                return WriteResult.Refuse("A summary cannot be empty.");
        }
        if (input.Log is not null && string.IsNullOrWhiteSpace(input.Log))
            return WriteResult.Refuse("A log entry cannot be empty.");

        var path = WorkstreamPath(input.Name);
        if (!File.Exists(path))
            return WriteResult.Refuse($"Workstream {input.Name} does not exist. Use ws new to create it.");
        if (Secrets(input) is { } secret)
            return secret;
        if (Read(path) is not { } text)
            return Unreadable($"workstreams/{input.Name}.md");
        var workstream = WorkstreamText.Parse(text);
        if (Broken(workstream.Problems, $"workstreams/{input.Name}.md") is { } broken)
            return broken;

        var body = MarkdownEdit.Body(text);
        if (input.Background is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.BackgroundSection, input.Background);
        if (input.Conventions is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.ConventionsSection, input.Conventions);
        if (input.State is not null)
            body = MarkdownEdit.SetSection(body, WorkstreamEdit.StateSection, input.State);
        if (input.Log is not null)
            body = WorkstreamEdit.AppendLog(body, input.Log, day, machine);

        var lines = Markdown.Lines(text);
        var summary = input.Summary?.Trim() ?? Markdown.ReadFrontMatter(lines).Scalar("summary")?.Trim();
        var status = input.Status ?? workstream.Status ?? "active";
        var note = await WriteAsync([(path, WorkstreamEdit.Compose(status, summary, body))], $"ws: update {input.Name}", cancellationToken);
        return WriteResult.Done($"Updated workstream {input.Name}.{note}");
    }

    private Task<WriteResult> DoLegacySetWorkstreamAsync(WriteOp op, CancellationToken cancellationToken)
    {
        var section = op.Section ?? "";
        var content = op.Content ?? "";
        return Heading(section) is { } refused
            ? Task.FromResult(refused)
            : EditLegacyWorkstreamAsync(op.Name!, op.ConfirmNoSecret ? null : section + "\n" + content + "\n" + op.Summary, $"ws: set {op.Name} {section.Trim()}",
                body => MarkdownEdit.SetSection(body, section.Trim(), content), op.Summary, null, cancellationToken);
    }

    private Task<WriteResult> DoLegacyLogWorkstreamAsync(WriteOp op, CancellationToken cancellationToken) =>
        EditLegacyWorkstreamAsync(op.Name!, op.ConfirmNoSecret ? null : op.Content, $"ws: log {op.Name}",
            body => WorkstreamEdit.AppendLog(body, op.Content ?? "", op.Date ?? Today, machine), null, null, cancellationToken);

    private Task<WriteResult> DoLegacyWorkstreamStatusAsync(WriteOp op, CancellationToken cancellationToken) =>
        op.Status is { } status && WorkstreamText.Statuses.Contains(status)
            ? EditLegacyWorkstreamAsync(op.Name!, op.Summary, $"ws: status {op.Name} {status}", body => body, op.Summary, status, cancellationToken)
            : Task.FromResult(WriteResult.Refuse($"Status must be one of {string.Join(", ", WorkstreamText.Statuses)}."));

    private async Task<WriteResult> EditLegacyWorkstreamAsync(
        string name, string? checkedText, string message, Func<List<string>, List<string>> edit, string? newSummary, string? status,
        CancellationToken cancellationToken)
    {
        if (newSummary is not null && IsMultiline(newSummary))
            return WriteResult.Refuse("A summary is one line.");
        if (!Markdown.IsSlug(name))
            return WriteResult.Refuse($"\"{name}\" is not a workstream name: use a-z, 0-9 and '-'.");
        if (checkedText is not null && Secrets([new WrittenText("text", checkedText)]) is { } secret)
            return secret;
        var path = WorkstreamPath(name);
        if ((File.Exists(path) ? Read(path) : WorkstreamEdit.Skeleton()) is not { } text)
            return Unreadable($"workstreams/{name}.md");
        var workstream = WorkstreamText.Parse(text);
        if (Broken(workstream.Problems, $"workstreams/{name}.md") is { } broken)
            return broken;

        var body = edit(MarkdownEdit.Body(text));
        var lines = Markdown.Lines(text);
        var summary = newSummary?.Trim() ?? Markdown.ReadFrontMatter(lines).Scalar("summary")?.Trim();
        var note = await WriteAsync([(path, WorkstreamEdit.Compose(status ?? workstream.Status ?? "active", summary, body))], message, cancellationToken);
        return WriteResult.Done($"Updated workstream {name}.{note}");
    }

    private static bool IsMultiline(string value) => value.Contains('\n') || value.Contains('\r');

    private static WriteResult? Secrets(WorkstreamInput input) =>
        input.ConfirmNoSecret
            ? null
            : Secrets([
                new WrittenText("summary", input.Summary ?? ""),
                new WrittenText("background", input.Background ?? ""),
                new WrittenText("conventions", input.Conventions ?? ""),
                new WrittenText("state", input.State ?? ""),
                new WrittenText("log", input.Log ?? ""),
            ]);

    private static WriteResult? Heading(string name) =>
        name.Trim().Length == 0 || name.Contains('\n') ? WriteResult.Refuse("A section name is one non-empty line.") : null;

    private static WriteResult? Secrets(IReadOnlyList<WrittenText> texts) =>
        CredentialCheck.Find(texts) is { Count: > 0 } found
            ? WriteResult.Refuse(string.Join('\n', found)
                + "\nRemove the secret and write again. If it is not a real secret (an example, a hash), add --confirm-no-secret.")
            : null;

    private static WriteResult? Broken(IReadOnlyList<Formats.FormatIssue> problems, string file) =>
        problems.Count == 0
            ? null
            : WriteResult.Refuse($"{file} has format problems; fix them first:\n" + string.Join('\n', problems.Select(problem => $"- {problem.Location}: {problem.Description}")));

    // "" for a file that does not exist yet; null for one that is not valid UTF-8, which must not be rewritten from nothing.
    private static string? Read(string path) => !File.Exists(path) ? "" : TextFile.Read(path)?.Text;

    private static WriteResult Unreadable(string file) =>
        WriteResult.Refuse($"{file} is not valid UTF-8; save it as UTF-8 first.");

    /// <summary>
    /// Writes the files that change and commits them. A failed commit leaves the files saved and says so: they are
    /// committed with the next write to them.
    /// </summary>
    private async Task<string> WriteAsync(IReadOnlyList<(string Path, string Text)> files, string message, CancellationToken cancellationToken)
    {
        var changed = files.Where(file => !File.Exists(file.Path) || TextFile.Read(file.Path) is not { } current || current.Text != file.Text).ToList();
        if (changed.Count == 0)
            return " Nothing changed.";
        foreach (var (path, text) in changed)
            TextFile.Write(path, text, hasBom: false);
        var git = new GitCli(contextPath);
        if (!git.IsRepositoryRoot())
            return "";
        var paths = changed.Select(file => Path.GetRelativePath(contextPath, file.Path).Replace('\\', '/')).ToArray();
        try
        {
            // Once files are on disk, finish the local commit without cancellation so a killed git never leaves index.lock behind.
            await git.RunAsync(CancellationToken.None, ["add", "--", .. paths]);
            string[] commitArgs = _currentOpId is { Length: > 0 } opId
                ? ["commit", "--quiet", "-m", message, "-m", $"{WriteOp.Trailer}: {opId}", "--", .. paths]
                : ["commit", "--quiet", "-m", message, "--", .. paths];
            await git.RunAsync(CancellationToken.None, commitArgs);
            _lastCommit = (await git.RunAsync(CancellationToken.None, "rev-parse", "HEAD")).Trim();
            return "";
        }
        catch (TacitException exception) when (exception.Error == TacitError.GitFailed)
        {
            return $" Not committed: the file is saved, but git failed ({exception.Message}). It is committed with the next write to it.";
        }
    }
}
