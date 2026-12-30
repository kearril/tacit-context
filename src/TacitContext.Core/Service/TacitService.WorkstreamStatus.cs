using TacitContext.Core.Documents;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace TacitContext.Core.Service;

internal sealed partial class TacitService
{
    /// <summary>
    /// Updates only the frontmatter <c>status</c> of an existing workstream for the Web console.
    /// Runs under the context repository lock, allows repairing a missing or invalid status while preserving all other
    /// frontmatter lines, line endings and body text verbatim, validates the rewritten file before writing to disk,
    /// rolls back if git fails, commits, refreshes managed blocks synchronously, and queues a push.
    /// </summary>
    public async Task<WorkstreamItem> UpdateWorkstreamStatusAsync(string name, string status, CancellationToken cancellationToken)
    {
        var trimmedStatus = status?.Trim() ?? "";
        if (!WorkstreamText.Statuses.Contains(trimmedStatus))
            throw new TacitException(TacitError.RequestInvalid, $"Status \"{trimmedStatus}\" must be one of: {string.Join(", ", WorkstreamText.Statuses)}.");
        if (!Markdown.IsSlug(name))
            throw new TacitException(TacitError.ContextNotFound, $"There is no workstream {name}.");

        var (item, changed) = await Context.WriteAsync(async () =>
        {
            var relative = $"workstreams/{name}.md";
            var path = Path.Combine(_settings.ContextPath, "workstreams", name + ".md");
            if (!File.Exists(path))
                throw new TacitException(TacitError.ContextNotFound, $"There is no workstream {name}.");
            if (TextFile.Read(path) is not { } file)
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} is not valid UTF-8.");

            var lines = Markdown.Lines(file.Text);
            var header = Markdown.ReadFrontMatter(lines);
            if (header.Root is null)
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} has no valid YAML frontmatter.");

            var parsed = WorkstreamText.Parse(file.Text);
            var nonStatusProblem = parsed.Problems.FirstOrDefault(issue => issue.Kind != "status");
            if (nonStatusProblem is not null)
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} has a format problem: {nonStatusProblem.Description}");

            var currentStatus = header.Scalar("status")?.Trim();
            if (string.Equals(currentStatus, trimmedStatus, StringComparison.Ordinal)
                && parsed.Problems.All(issue => issue.Kind != "status"))
                return (new WorkstreamItem(name, trimmedStatus, parsed.Summary), false);

            var updatedText = RewriteFrontMatterStatus(name, file.Text, lines, header, trimmedStatus);
            var updated = WorkstreamText.Parse(updatedText);
            if (updated.Problems.Count > 0 || !string.Equals(updated.Status, trimmedStatus, StringComparison.Ordinal))
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} frontmatter cannot be safely updated in place.");

            if (await Context.WriteBlockerAsync() is { } blocker)
                throw new TacitException(TacitError.GitFailed, blocker);

            TextFile.Write(path, updatedText, file.HasBom);
            try
            {
                var git = new GitCli(_settings.ContextPath);
                await git.RunAsync(CancellationToken.None, "add", "--", relative);
                if ((await git.TryRunAsync(CancellationToken.None, "diff", "--cached", "--quiet", "--", relative)).ExitCode != 0)
                    await git.RunAsync(CancellationToken.None, "commit", "--quiet", "-m", $"workstream: {name} status -> {trimmedStatus}", "--", relative);
            }
            catch
            {
                TextFile.Write(path, file.Text, file.HasBom);
                await new GitCli(_settings.ContextPath).TryRunAsync(CancellationToken.None, "reset", "--quiet", "HEAD", "--", relative);
                throw;
            }

            Refresh();
            return (new WorkstreamItem(name, trimmedStatus, updated.Summary), true);
        }, cancellationToken);

        if (changed)
            _pushContext.Request();
        return item;
    }

    private static string RewriteFrontMatterStatus(string name, string originalText, string[] lines, FrontMatter header, string status)
    {
        var root = header.Root!;
        if (root.Style != MappingStyle.Block)
            throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} uses flow-style YAML frontmatter that cannot be edited line-by-line.");

        var lineCount = Markdown.LineCount(lines);
        // Opening '---' is at index 0; YAML line L (1-based) maps to lines[L]; closing '---' is at bodyStart - 1.
        var closeIndex = header.BodyStart - 1;
        var entries = root.Children
            .Select(pair => (Key: pair.Key, Value: pair.Value, StartLine: (int)pair.Key.Start.Line))
            .OrderBy(entry => entry.StartLine)
            .ToList();

        var statusIndex = entries.FindIndex(entry => entry.Key is YamlScalarNode scalar && string.Equals(scalar.Value, "status", StringComparison.Ordinal));
        var output = new List<string>(lineCount + 1);

        if (statusIndex >= 0)
        {
            var statusEntry = entries[statusIndex];
            var startLine = statusEntry.StartLine;
            if (startLine < 1 || startLine >= closeIndex)
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} has an unreadable status line.");
            // Refuse single-line multi-key constructs so replacing this line never touches another key.
            if (entries.Any(entry => !ReferenceEquals(entry.Key, statusEntry.Key) && entry.StartLine == startLine))
                throw new TacitException(TacitError.ContextInvalid, $"Workstream {name} frontmatter shares a line with another key.");

            var nextKeyLine = statusIndex + 1 < entries.Count ? entries[statusIndex + 1].StartLine : closeIndex;
            var valueEnd = statusEntry.Value.End;
            var rawEndExclusive = (int)valueEnd.Line > startLine && valueEnd.Column == 1
                ? (int)valueEnd.Line
                : (int)valueEnd.Line + 1;
            var endExclusive = Math.Clamp(rawEndExclusive, startLine + 1, Math.Min(nextKeyLine, closeIndex));

            var indent = LeadingIndent(lines[startLine]);
            for (var i = 0; i < startLine; i++)
                output.Add(lines[i]);
            output.Add($"{indent}status: {status}");
            for (var i = endExclusive; i < lineCount; i++)
                output.Add(lines[i]);
        }
        else
        {
            var insertAt = entries.Count > 0 && entries[0].StartLine >= 1 && entries[0].StartLine < closeIndex
                ? entries[0].StartLine
                : 1;
            var indent = entries.Count > 0 && insertAt < closeIndex ? LeadingIndent(lines[insertAt]) : "";
            for (var i = 0; i < insertAt; i++)
                output.Add(lines[i]);
            output.Add($"{indent}status: {status}");
            for (var i = insertAt; i < lineCount; i++)
                output.Add(lines[i]);
        }

        var newline = TextFile.NewlineOf(originalText);
        var hasTrailingNewline = originalText.EndsWith('\n');
        return string.Join(newline, output) + (hasTrailingNewline ? newline : "");
    }

    private static string LeadingIndent(string line)
    {
        var count = 0;
        while (count < line.Length && (line[count] == ' ' || line[count] == '\t'))
            count++;
        return line[..count];
    }
}
