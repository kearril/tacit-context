using System.Text.RegularExpressions;
using TacitContext.Core.Documents;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Service;

internal sealed partial class TacitService
{
    /// <summary>
    /// Updates only the frontmatter <c>status</c> of an existing workstream for the Web console.
    /// Runs under the context repository lock, allows repairing a missing or invalid status while preserving all other
    /// frontmatter lines and body text verbatim, commits, refreshes managed blocks synchronously, and queues a push.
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

            var updatedText = RewriteFrontMatterStatus(lines, header.BodyStart, trimmedStatus);
            TextFile.Write(path, updatedText, file.HasBom);

            var git = new GitCli(_settings.ContextPath);
            await git.RunAsync(CancellationToken.None, "add", "--", relative);
            if ((await git.TryRunAsync(CancellationToken.None, "diff", "--cached", "--quiet", "--", relative)).ExitCode != 0)
                await git.RunAsync(CancellationToken.None, "commit", "--quiet", "-m", $"workstream: {name} status -> {trimmedStatus}", "--", relative);

            Refresh();
            var updated = WorkstreamText.Parse(updatedText);
            return (new WorkstreamItem(name, trimmedStatus, updated.Summary), true);
        }, cancellationToken);

        if (changed)
            _pushContext.Request();
        return item;
    }

    private static string RewriteFrontMatterStatus(string[] lines, int bodyStart, string status)
    {
        var lineCount = Markdown.LineCount(lines);
        // Opening '---' is at index 0; closing '---' is at bodyStart - 1.
        var closeIndex = bodyStart - 1;
        var output = new List<string>(lineCount + 1) { lines[0] };
        var replaced = false;

        for (var i = 1; i < closeIndex; i++)
        {
            if (!replaced && StatusKeyLine().IsMatch(lines[i]))
            {
                output.Add($"status: {status}");
                replaced = true;
                // Skip any indented continuation lines of a multi-line/block status value.
                while (i + 1 < closeIndex && IsIndentedContinuation(lines[i + 1]))
                    i++;
                continue;
            }
            output.Add(lines[i]);
        }

        if (!replaced)
            output.Insert(1, $"status: {status}");

        for (var i = closeIndex; i < lineCount; i++)
            output.Add(lines[i]);

        return string.Join('\n', output) + "\n";
    }

    private static bool IsIndentedContinuation(string line) =>
        line.Length > 0 && (line[0] == ' ' || line[0] == '\t');

    [GeneratedRegex(@"^status\s*:")]
    private static partial Regex StatusKeyLine();
}
