using Microsoft.Extensions.Logging;
using TacitContext.Core.Git;

namespace TacitContext.Core.Sync;

internal enum RepoState
{
    /// <summary>Up to date with origin.</summary>
    Synced,

    /// <summary>No origin: commits stay local, which is fine.</summary>
    Local,

    /// <summary>Origin could not be reached; commits wait to be pushed.</summary>
    Offline,

    /// <summary>A conflict needs the user; automatic sync of this repository waits for `tacit sync`.</summary>
    Paused,
}

internal sealed record RepoStatus(string Repo, string Path, RepoState State, int Ahead, string? Message, bool Pulled = false);

/// <summary>
/// Keeps one repository in step with its git origin: commits hand edits, fetches and rebases, pushes. When a rebase
/// conflicts, the repository is paused until the user resolves it with git and runs `tacit sync`.
/// A failed fetch or push never fails a write: the commits wait for the next sync. Syncs, hand-edit commits and the
/// writes given to <see cref="WriteAsync{T}"/> share one lock.
/// <c>pulled</c> is told, under the lock, whenever a sync brought in commits, whichever sync it was.
/// </summary>
internal sealed class RepoSync(
    string name,
    string repoPath,
    string stateDirectory,
    ILogger logger,
    Action? pulled = null)
{
    private const int Attempts = 3;
    private static readonly string[] Operations = ["rebase-merge", "rebase-apply", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD"];
    private readonly GitCli _git = new(repoPath);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private RepoStatus? _last;

    public string Name => name;

    private string PausePath => Path.Combine(stateDirectory, $"sync-{name}-paused.txt");

    /// <summary>The state of the last sync, or of the pause the user has to clear.</summary>
    public RepoStatus Status
    {
        get
        {
            try
            {
                return new RepoStatus(name, repoPath, RepoState.Paused, _last?.Ahead ?? 0, File.ReadAllText(PausePath));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return _last ?? new RepoStatus(name, repoPath, RepoState.Synced, 0, null);
            }
        }
    }

    /// <summary>Commits each changed file the user edited by hand as "manual: &lt;path&gt;"; true when any was committed.</summary>
    public Task<bool> CommitHandEditsAsync(CancellationToken cancellationToken) =>
        LockedAsync(CommitHandEditsLockedAsync, cancellationToken);

    /// <summary>Pulls and pushes. <paramref name="manual"/> (`tacit sync`) also clears a pause once the user resolved it.</summary>
    public Task<RepoStatus> SyncAsync(bool manual, CancellationToken cancellationToken) =>
        LockedAsync(() => CycleAsync(push: true, manual, cancellationToken), cancellationToken);

    /// <summary>
    /// Commits any pending hand edits first (even while offline or paused, so a service write never absorbs them),
    /// then brings in the remote when online and runs the write.
    /// </summary>
    public Task<T> WriteAsync<T>(Func<Task<T>> write, CancellationToken cancellationToken) =>
        LockedAsync(async () =>
        {
            await CommitHandEditsLockedAsync();
            if (_last?.State is not RepoState.Offline)
                await CycleAsync(push: false, manual: false, cancellationToken);
            return await write();
        }, cancellationToken);

    /// <summary>
    /// Returns a reason why git writes must not run right now (an active index.lock or unfinished rebase/merge), or
    /// null when the working tree is ready for a commit. Call under <see cref="WriteAsync{T}"/>.
    /// </summary>
    public async Task<string?> WriteBlockerAsync()
    {
        if (await IndexLockExistsAsync())
            return $"A git index.lock file is present in {repoPath}: wait for git to finish or remove the stale lock, then retry.";
        if (await OperationInProgressAsync())
            return $"A git rebase or merge is in progress in {repoPath}: finish or abort it with git, then retry.";
        return null;
    }

    private async Task<T> LockedAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return await work();
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<RepoStatus> CycleAsync(bool push, bool manual, CancellationToken cancellationToken)
    {
        try
        {
            _last = await AttemptAsync(push, manual, cancellationToken);
            if (_last.State == RepoState.Paused)
                logger.LogWarning("Sync of {Repo} is paused: {Message}", name, _last.Message);
        }
        catch (TacitException exception) when (exception.Error == TacitError.GitFailed)
        {
            logger.LogWarning("Sync of {Repo} failed: {Message}", name, exception.Message);
            _last = new RepoStatus(name, repoPath, RepoState.Offline, _last?.Ahead ?? 0, exception.Message);
        }

        if (_last.Pulled)
            pulled?.Invoke();
        return _last;
    }

    private async Task<RepoStatus> AttemptAsync(bool push, bool manual, CancellationToken cancellationToken)
    {
        if (await IndexLockExistsAsync())
            return Paused($"A git index.lock file is present in {repoPath}: wait for git to finish or remove the stale lock, then run `tacit sync`.");

        if (File.Exists(PausePath))
        {
            if (!manual)
                return Status;
            if (await OperationInProgressAsync())
                return Paused($"A git rebase or merge is still in progress in {repoPath}: finish or abort it with git, then run `tacit sync`.");
            File.Delete(PausePath);
        }
        else if (await OperationInProgressAsync())
        {
            return Paused($"A git rebase or merge is still in progress in {repoPath}: finish or abort it with git, then run `tacit sync`.");
        }

        if (await BranchAsync() is not { } branch)
            return Paused($"{repoPath} is not on a branch: check one out with git, then run `tacit sync`.");
        await CommitHandEditsLockedAsync();
        if ((await _git.TryRunAsync(CancellationToken.None, "remote", "get-url", "origin")).ExitCode != 0)
            return new RepoStatus(name, repoPath, RepoState.Local, 0, null);

        var pulled = false;
        var tracking = $"refs/remotes/origin/{branch}";
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                await _git.RunRemoteAsync(cancellationToken, "fetch", "--quiet", "origin");
            }
            catch (TacitException exception) when (exception.Error == TacitError.GitFailed)
            {
                return new RepoStatus(name, repoPath, RepoState.Offline, await AheadAsync(tracking), exception.Message, pulled);
            }

            var empty = !await HasRefAsync(tracking);
            if (!empty && await CountAsync($"HEAD..{tracking}") > 0)
            {
                if (await RebaseOntoAsync(tracking) is { } paused)
                    return paused;
                pulled = true;
            }

            var ahead = await AheadAsync(tracking);
            if (!push || ahead == 0)
                return new RepoStatus(name, repoPath, RepoState.Synced, ahead, null, pulled);

            try
            {
                // An empty remote: this machine's history starts it.
                await _git.RunRemoteAsync(cancellationToken, "push", "--quiet", "origin", $"HEAD:refs/heads/{branch}");
            }
            catch (TacitException exception) when (exception.Error == TacitError.GitFailed && !empty && IsRejected(exception.Message))
            {
                logger.LogInformation("Push of {Repo} was refused, retrying: {Error}", name, exception.Message);
                continue;
            }
            catch (TacitException exception) when (exception.Error == TacitError.GitFailed)
            {
                return new RepoStatus(name, repoPath, RepoState.Offline, ahead, exception.Message, pulled);
            }

            await _git.TryRunAsync(CancellationToken.None, "fetch", "--quiet", "origin", $"refs/heads/{branch}:{tracking}");
            return new RepoStatus(name, repoPath, RepoState.Synced, 0, null, pulled);
        }

        return new RepoStatus(name, repoPath, RepoState.Offline, await AheadAsync(tracking), "The remote kept moving; the push is retried at the next sync.", pulled);
    }

    // A push refused because the remote moved on, as opposed to one that could not reach it or was not allowed.
    private static bool IsRejected(string message) =>
        message.Contains("[rejected]", StringComparison.Ordinal) || message.Contains("non-fast-forward", StringComparison.Ordinal)
        || message.Contains("fetch first", StringComparison.Ordinal);

    // Null when the local commits now sit on the remote; a paused status when the user has to resolve a conflict.
    private async Task<RepoStatus?> RebaseOntoAsync(string tracking)
    {
        if (await CountAsync($"{tracking}..HEAD") == 0)
        {
            await _git.RunAsync(CancellationToken.None, "merge", "--ff-only", "--quiet", tracking);
            return null;
        }

        var (code, _, error) = await _git.TryRunAsync(CancellationToken.None, "-c", "rebase.autoStash=false", "rebase", "--quiet", tracking);
        if (code == 0)
            return null;

        if (!await OperationInProgressAsync())
            throw new TacitException(TacitError.GitFailed, $"git rebase failed: {error.Trim()}");
        await _git.RunAsync(CancellationToken.None, "rebase", "--abort");
        return Paused($"Pulling {name} conflicts with local commits in {repoPath}. Resolve it with git (pull --rebase), then run `tacit sync`.");
    }

    private async Task<bool> CommitHandEditsLockedAsync()
    {
        if (await IndexLockExistsAsync() || await OperationInProgressAsync() || await BranchAsync() is null)
            return false;
        var entries = (await _git.RunAsync(CancellationToken.None, "status", "--porcelain", "-z", "--untracked-files=all"))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new List<string[]>();
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Length < 4)
                continue;
            var path = entries[i][3..];
            // A rename or copy is followed by its old path; a rename commits both together.
            if (entries[i][0] is 'R' or 'C' && i + 1 < entries.Length)
            {
                var old = entries[++i];
                changes.Add(entries[i - 1][0] == 'R' ? [path, old] : [path]);
            }
            else
            {
                changes.Add([path]);
            }
        }

        var committed = false;
        foreach (var paths in changes.Where(paths => !IsEditorLeftover(paths[0])).DistinctBy(paths => paths[0]))
        {
            await _git.RunAsync(CancellationToken.None, "add", "--all", "--", paths[0]);
            if ((await _git.TryRunAsync(CancellationToken.None, ["diff", "--cached", "--quiet", "--", .. paths])).ExitCode == 0)
                continue;
            await _git.RunAsync(CancellationToken.None, ["commit", "--quiet", "-m", $"manual: {paths[0]}", "--", .. paths]);
            committed = true;
        }
        return committed;
    }

    // Swap, backup, lock and atomic-write temp files: never context, and may hold unsaved text.
    private static bool IsEditorLeftover(string path)
    {
        var file = path[(path.LastIndexOf('/') + 1)..];
        return file.EndsWith('~') || file.StartsWith(".#", StringComparison.Ordinal) || (file.StartsWith('#') && file.EndsWith('#'))
            || file is ".DS_Store" or "Thumbs.db"
            || file.EndsWith(".tacit-tmp", StringComparison.Ordinal)
            || (file.StartsWith('.') && (file.EndsWith(".swp", StringComparison.Ordinal) || file.EndsWith(".swo", StringComparison.Ordinal) || file.EndsWith(".swx", StringComparison.Ordinal)));
    }

    private RepoStatus Paused(string message)
    {
        Directory.CreateDirectory(stateDirectory);
        File.WriteAllText(PausePath, message);
        return new RepoStatus(name, repoPath, RepoState.Paused, _last?.Ahead ?? 0, message);
    }

    private async Task<bool> IndexLockExistsAsync()
    {
        var path = Path.GetFullPath((await _git.RunAsync(CancellationToken.None, "rev-parse", "--git-path", "index.lock")).Trim(), repoPath);
        return File.Exists(path);
    }

    private async Task<bool> OperationInProgressAsync()
    {
        foreach (var operation in Operations)
        {
            var path = Path.GetFullPath((await _git.RunAsync(CancellationToken.None, "rev-parse", "--git-path", operation)).Trim(), repoPath);
            if (Path.Exists(path))
                return true;
        }
        return false;
    }

    private async Task<string?> BranchAsync()
    {
        var (code, output, _) = await _git.TryRunAsync(CancellationToken.None, "symbolic-ref", "--quiet", "--short", "HEAD");
        return code == 0 ? output.Trim() : null;
    }

    private async Task<bool> HasRefAsync(string reference) =>
        (await _git.TryRunAsync(CancellationToken.None, "rev-parse", "--verify", "--quiet", reference)).ExitCode == 0;

    private async Task<int> AheadAsync(string tracking) =>
        await CountAsync(await HasRefAsync(tracking) ? $"{tracking}..HEAD" : "HEAD");

    private async Task<int> CountAsync(string range) =>
        int.TryParse((await _git.TryRunAsync(CancellationToken.None, "rev-list", "--count", range)).Output.Trim(), out var count) ? count : 0;
}
