using System.Text;
using TacitContext.Core.Documents;

namespace TacitContext.Core.Injection;

/// <summary>A client whose context file carries the managed block, as config.yaml names it.</summary>
internal sealed record ContextClient(string Name, string ContextFile);

/// <summary>
/// The managed block of a client's context file: the machine, the persona rules that apply on this machine and
/// client (with their {...} prefix dropped), the trigger of each domain that keeps a rule here, the active workstreams,
/// and the fixed context principles. Transcripts never go in.
/// </summary>
internal static class ManagedBlock
{
    public static string Render(string machine, string? description, string client, PersonaText persona, IEnumerable<(string Slug, WorkstreamText Text)> workstreams)
    {
        bool Applies(PersonaRule rule) => rule.Tags is null || rule.Tags.Matches(machine, client);

        var block = new StringBuilder();
        block.Append(ResidentBlock.BeginMarker).Append('\n');
        block.Append("Machine: ").Append(machine);
        if (!string.IsNullOrWhiteSpace(description))
            block.Append(" — ").Append(Inline(description));
        block.Append('\n');

        foreach (var name in PersonaText.SectionNames)
        {
            var rules = persona.Section(name)?.Rules.Where(Applies).ToList() ?? [];
            if (rules.Count > 0)
                Section(block, name, null, rules.Select(rule => Item(rule.Text)));
        }

        var domains = persona.Domains
            .Where(domain => domain.Trigger is not null && domain.Sections.Any(section => section.Rules.Any(Applies)))
            .Select(domain => $"- {domain.Slug}: {Inline(domain.Trigger ?? "")}")
            .ToList();
        if (domains.Count > 0)
            Section(block, "Domains", $"When one applies, run `tacit persona <domain> --client {client}` and follow its rules.", domains);

        var active = workstreams
            .Where(workstream => workstream.Text.Status == "active")
            .OrderBy(workstream => workstream.Slug, StringComparer.Ordinal)
            .Select(workstream => $"- {workstream.Slug}: {Inline(workstream.Text.Summary)}")
            .ToList();
        if (active.Count > 0)
            Section(block, "Workstreams", "Active workstreams — when the work enters one, run `tacit ws show <name>` first.", active);

        Section(
            block,
            "Context",
            "TacitContext is the user's local, cross-device, cross-client personal context layer (persona, workstreams, evergreen notes, and past conversations). This block is a read-only projection — never edit it directly.",
            [
                "- Ground truth: verify what current files, commands or tools show before relying on saved context.",
                "- Lookup: before guessing prior context or past conversations not visible in this session or workspace, look them up — run `tacit docs how-to-search` before querying (if not yet read in this session).",
                "- Writing (proactive — no need to ask): run `tacit docs how-to-write` first (if not yet read in this session), write right away when asked, and proactively:",
                "  - update an existing workstream when work wraps up, pauses, finishes, or diverges from its recorded state;",
                "  - save or update a `pages/` note when work uncovers a non-obvious pitfall or root cause, a reusable decision, research findings, or cross-session reference facts (skip one-off details or what current files and git history already show), and briefly mention what you saved.",
                "- Ask first: only edit `persona.md` or create a new workstream when the user asks or agrees; if you notice a lasting preference or correction, mention it briefly and wait for confirmation.",
                "- Usage: when you or the user need an overview of TacitContext or how to use it, run `tacit docs how-to-use`.",
            ]);
        block.Append(ResidentBlock.EndMarker);
        return block.ToString();
    }

    // A rule that spans lines (an indented code block) keeps its lines under the bullet.
    private static string Item(string text) => "- " + Defused(text).Replace("\n", "\n  ", StringComparison.Ordinal);

    // One line of user text: a multi-line summary or trigger must not add headings or lines to the block.
    private static string Inline(string text) => Defused(string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));

    // User text that reads as a block marker would end the block early and break the file for every later render.
    private static string Defused(string text) => text.Replace("<!-- tacit:", "&lt;!-- tacit:", StringComparison.Ordinal);

    private static void Section(StringBuilder block, string title, string? guidance, IEnumerable<string> lines)
    {
        block.Append('\n').Append("## ").Append(title).Append('\n');
        if (guidance is not null)
            block.Append(guidance).Append('\n');
        foreach (var line in lines)
            block.Append(line).Append('\n');
    }
}

/// <summary>The context files written, and why the others could not be.</summary>
internal sealed record InjectionResult(IReadOnlyList<string> Changed, IReadOnlyList<string> Failed);

/// <summary>
/// Renders the managed block into each client's context file from context/persona.md and context/workstreams/. A file is
/// written only when its block changes; text outside the block is kept byte for byte, and a missing file is created.
/// </summary>
internal sealed class ContextInjector
{
    private readonly string _contextPath;
    private readonly string _machine;
    private readonly string? _description;
    private readonly IReadOnlyList<ContextClient> _clients;

    public ContextInjector(string contextPath, string machine, string? description, IReadOnlyList<ContextClient> clients)
    {
        _contextPath = contextPath;
        _machine = machine;
        _description = description;
        _clients = clients.Select(client => client with { ContextFile = Path.GetFullPath(client.ContextFile) }).ToList();
        // Two clients on one file would overwrite each other's block on every refresh.
        if (_clients.GroupBy(client => client.ContextFile, PathComparer).FirstOrDefault(group => group.Count() > 1) is { } shared)
            throw new ArgumentException($"Clients {string.Join(", ", shared.Select(client => client.Name))} share the context file {shared.Key}.", nameof(clients));
    }

    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Renders every client's block; returns the context files that changed. While persona.md or a workstream is not
    /// valid UTF-8, the blocks are left as they are rather than rendered without it.
    /// </summary>
    public InjectionResult Refresh()
    {
        if (Read(Path.Combine(_contextPath, "persona.md")) is not { } personaText)
            return new InjectionResult([], []);
        var persona = PersonaText.Parse(personaText);
        var directory = Path.Combine(_contextPath, "workstreams");
        var workstreams = new List<(string Slug, WorkstreamText Text)>();
        foreach (var path in Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.md") : [])
        {
            var slug = Path.GetFileNameWithoutExtension(path);
            if (!Markdown.IsSlug(slug))
                continue;
            if (Read(path) is not { } text)
                return new InjectionResult([], []);
            workstreams.Add((slug, WorkstreamText.Parse(text)));
        }

        var changed = new List<string>();
        var failed = new List<string>();
        foreach (var client in _clients)
        {
            var block = ManagedBlock.Render(_machine, _description, client.Name, persona, workstreams);
            try
            {
                if (ContextFile.Put(client.ContextFile, block))
                    changed.Add(client.ContextFile);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException || exception is TacitException { Error: TacitError.MarkersBroken or TacitError.FileNotUtf8 })
            {
                // One broken or locked context file must not keep the other clients stale or crash startup.
                failed.Add(exception.Message);
            }
        }

        return new InjectionResult(changed, failed);
    }

    // "" for a file not written yet, null for one that is not valid UTF-8.
    private static string? Read(string path) => TextFile.Read(path)?.Text;
}
