using TacitContext.Core.Git;
using TacitContext.Core.Search;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Service;

internal sealed partial class TacitService
{
    /// <summary>
    /// Clears captured transcripts belonging strictly to this machine: one session by id, one client folder, or all of
    /// this machine's raw archives. Commits deletions to git, updates state/capture.db and synchronously updates the index.
    /// </summary>
    public async Task<RawClearResult> ClearRawAsync(string? id, string? client, CancellationToken cancellationToken)
    {
        if (id is not null && string.IsNullOrWhiteSpace(id))
            throw new TacitException(TacitError.RequestInvalid, "id must not be blank.");
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new TacitException(TacitError.RequestInvalid, "client must not be blank.");
        var hasId = id is not null;
        var hasClient = client is not null;
        if (hasId && hasClient)
            throw new TacitException(TacitError.RequestInvalid, "Specify either id or client, not both.");

        if (hasId)
        {
            if (!RawIndex.TryParseRawTarget(id, allowLineRange: false, out var target, out var idError, "Clearing a transcript"))
                throw new TacitException(TacitError.RequestInvalid, idError);

            var resolution = Index.ResolveRawId(target.BareId, _time.LocalTimeZone);
            var bare = resolution.Kind switch
            {
                RawIdResolutionKind.Found => resolution.CanonicalId!,
                RawIdResolutionKind.NotFound => throw new TacitException(TacitError.ContextNotFound, $"No transcript {id}."),
                RawIdResolutionKind.Ambiguous => throw new TacitException(TacitError.RawIdAmbiguous, RawIndex.FormatAmbiguousIdMessage(id!, resolution.Candidates!)),
                _ => throw new TacitException(TacitError.RequestInvalid, $"\"{id}\" is not a valid transcript id (expected [raw:]machine/client/YYYY-MM/session or a hex prefix of at least 6 characters)."),
            };
            var parts = bare.Split('/');
            if (!string.Equals(parts[0], _settings.Machine.Name, StringComparison.Ordinal))
                throw new TacitException(TacitError.RequestInvalid, $"Cannot clear transcripts from machine \"{parts[0]}\"; only \"{_settings.Machine.Name}\" can be cleared here.");

            var relPath = bare + ".jsonl";
            var fullPath = Path.Combine(_settings.RawPath, relPath);
            await Raw.WriteAsync(async () =>
            {
                if (!File.Exists(fullPath))
                    throw new TacitException(TacitError.ContextNotFound, $"No transcript raw:{bare}.");
                File.Delete(fullPath);
                PruneEmptyDirectories(Path.GetDirectoryName(fullPath), _settings.RawPath);
                try
                {
                    await CommitRawDeletionAsync(relPath, $"raw: clear session {bare}");
                }
                finally
                {
                    _collector.Marks.ClearOutput(relPath);
                    Index.Sync();
                }
                return 0;
            }, cancellationToken);
            _pushRaw.Request();
            return new RawClearResult(1, "session");
        }

        if (hasClient)
        {
            var trimmedClient = client!.Trim();
            if (!TranscriptCollector.SafeId().IsMatch(trimmedClient))
                throw new TacitException(TacitError.RequestInvalid, $"\"{client}\" is not a valid client name.");

            var relTarget = $"{_settings.Machine.Name}/{trimmedClient}";
            var removed = await Raw.WriteAsync(async () =>
            {
                var count = DeleteTranscriptsUnder(Path.Combine(_settings.RawPath, _settings.Machine.Name, trimmedClient));
                try
                {
                    await CommitRawDeletionAsync(relTarget, $"raw: clear {trimmedClient} sessions on {_settings.Machine.Name}");
                }
                finally
                {
                    _collector.Marks.DeleteClient(trimmedClient);
                    Index.Sync();
                }
                return count;
            }, cancellationToken);
            if (removed > 0)
                _pushRaw.Request();
            return new RawClearResult(removed, "client");
        }

        var machineRemoved = await Raw.WriteAsync(async () =>
        {
            var count = DeleteTranscriptsUnder(Path.Combine(_settings.RawPath, _settings.Machine.Name));
            try
            {
                await CommitRawDeletionAsync(_settings.Machine.Name, $"raw: clear all sessions on {_settings.Machine.Name}");
            }
            finally
            {
                _collector.Marks.ClearAll();
                Index.Sync();
            }
            return count;
        }, cancellationToken);
        if (machineRemoved > 0)
            _pushRaw.Request();
        return new RawClearResult(machineRemoved, "machine");
    }

    private int DeleteTranscriptsUnder(string folder)
    {
        if (!Directory.Exists(folder))
            return 0;
        var files = Directory.EnumerateFiles(folder, "*.jsonl", SearchOption.AllDirectories).ToList();
        foreach (var file in files)
        {
            File.Delete(file);
            PruneEmptyDirectories(Path.GetDirectoryName(file), _settings.RawPath);
        }
        PruneEmptyDirectories(folder, _settings.RawPath);
        return files.Count;
    }

    private static void PruneEmptyDirectories(string? directory, string root)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        while (directory is not null)
        {
            var currentFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (string.Equals(currentFull, rootFull, comparison) || !currentFull.StartsWith(rootFull + Path.DirectorySeparatorChar, comparison))
                break;
            if (!Directory.Exists(currentFull) || Directory.EnumerateFileSystemEntries(currentFull).Any())
                break;
            Directory.Delete(currentFull);
            directory = Path.GetDirectoryName(currentFull);
        }
    }

    private async Task CommitRawDeletionAsync(string target, string message)
    {
        var git = new GitCli(_settings.RawPath);
        if (!git.IsRepositoryRoot())
            return;
        var fullTarget = Path.Combine(_settings.RawPath, target);
        var tracked = await git.TryRunAsync(CancellationToken.None, "ls-files", "--", target);
        if (!File.Exists(fullTarget) && !Directory.Exists(fullTarget) && string.IsNullOrWhiteSpace(tracked.Output))
            return;
        await git.RunAsync(CancellationToken.None, "add", "-A", "--", target);
        if ((await git.TryRunAsync(CancellationToken.None, "diff", "--cached", "--quiet", "--", target)).ExitCode == 0)
            return;
        await git.RunAsync(CancellationToken.None, "commit", "--quiet", "-m", message, "--", target);
    }
}
