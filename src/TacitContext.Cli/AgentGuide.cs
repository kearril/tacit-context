using System.Text;

namespace TacitContext.Cli;

/// <summary>What `tacit guide` prints: the manual an agent reads before it uses context.</summary>
internal static class AgentGuide
{
    public static string Build(string contextPath) => $$"""
        # TacitContext for agents

        Context directory on this machine: {{contextPath}}
        All editable files below (`persona.md`, `workstreams/<name>.md`, `pages/<slug>.md`) live inside this directory.

        Context has four layers. Pick the layer that fits and write proactively when it will save time later.

        - Persona (`persona.md`): how the user wants you to work. Edit this file directly with your file tools only when the
          user asks or agrees; if you notice a lasting preference or correction on your own, mention it briefly in your reply
          and wait for confirmation.
        - Workstreams (`workstreams/<name>.md`): one handoff per piece of work with a goal and a next step. Default sections
          Background, Conventions, State, Log (latest 4 kept); status active, paused or done. Link related pages with `[[slug]]`
          so `tacit ws show` displays their summaries. Ask the user before creating a new workstream; for fine edits or custom
          sections, edit `workstreams/<name>.md` directly and run `tacit check`.
        - Pages (`pages/<slug>.md`): evergreen handbook notes — design decisions, troubleshooting lessons and reference facts
          useful in future sessions. Create, edit and delete files under `pages/` directly with your file tools.
        - Transcripts (`raw/`): your sessions as captured. Never edited; search semantically with `tacit raw search`, look up keywords with `tacit raw find`, or read by id.

        ## Editing pages (`pages/<slug>.md`)

        - Flat lowercase slug filename (`a-z`, `0-9`, `-`), UTF-8 Markdown with three YAML frontmatter keys:
          ```yaml
          ---
          title: Short descriptive title
          summary: One-line summary of the conclusion or scope
          updated: YYYY-MM-DD
          ---
          ```
        - `title` and `summary` are required single lines; `updated` is today's date (`YYYY-MM-DD`); the body must be non-empty.
        - Before creating a new page, run `tacit page search` or `tacit page list` to avoid duplicates. When a page is outdated,
          edit it in place (refreshing `updated`) or delete the file — git history and `raw/` preserve past versions.
        - Link new or updated pages with `[[slug]]` right away (never link to a missing page): add `[[slug]]` to related pages
          and, whenever a page belongs to a workstream, add `[[slug]]` to `workstreams/<name>.md` in a persistent section
          (`Background`, `State` or `## References`, not only the rolling 4-entry `Log`) so `tacit ws show` and the graph
          surface it.
        - Keep pages free of secrets.
        - After adding, editing or deleting files under `pages/`, run `tacit check`. The running service reindexes, embeds,
          commits and pushes automatically after a short quiet period.

        ## Editing `persona.md`

        - Global sections (exact `##` headings, no duplicates): `## Must`, `## Defaults`, `## About me`, `## Capabilities`.
        - Domain blocks: `## Domain: <slug>` (lowercase letters, digits, hyphens) followed by a non-empty `Trigger: <when>` line,
          then `### Must`, `### Defaults`, `### About me`, or `### Capabilities` subsections.
        - Scope prefix (optional): start a bullet with `{expr}` (comma = AND, `|` = OR, e.g. `- {workstation,claude|omp} ...`)
          to apply only on matching machines or clients. Keep each bullet self-contained and free of secrets.
        - After editing `persona.md` (or a workstream file directly), run `tacit check` to validate its format. The running
          service refreshes client managed blocks, commits and pushes automatically after a short quiet period.

        ## Write guidelines

        - Write whatever will save time in a future session: design decisions and trade-offs, root causes and workarounds,
          non-obvious setup or API facts, and workstream handoffs. Skip what the code or git history already shows, and skip
          one-off scratch notes.
        - Workstream writes (`ws new`, `ws update`) refuse text that looks like a secret; if it is not one, repeat with
          `--confirm-no-secret`. For direct file edits (`persona.md`, `pages/`, `workstreams/`), `tacit check` flags
          high-confidence secrets.

        ## Search tips

        - Default hybrid search (`page search`, `raw search`): write a specific question or phrase with key identifiers rather
          than a single broad word — the decision model judges each candidate excerpt against your query as a question.
          Boolean operators (`AND`, `OR`, `NOT`) and quoted phrases are not supported; narrow transcripts with `--since`,
          `--until`, `--cwd`, `--machine` or `--client`.
        - Lexical lookup (`raw find`): skips models and runs pure FTS5, newest sessions first (`--sort relevance` for BM25).
          Separate distinct keywords with spaces (not commas or punctuation); all terms must appear in the same dialogue chunk
          (including session title, project and bounded tool summaries) unless `--any` is set. Closed `"quoted phrases"` match
          adjacent terms; regex and boolean operators (`AND`, `OR`, `NOT`) are not supported and punctuation acts as a token
          separator. If a matching excerpt does not show the keyword, inspect folded tool calls with
          `tacit raw show <id>#L<from>-<to> --tools`.

        ## Commands

        Needs `tacit serve` running, except offline commands (`guide`, `help`, `init`, `check`, `probe`).

        Pages:
          tacit page list [--limit <n>] [--verbose]
          tacit page show <slug>
          tacit page search "<query>" [--limit <n>]

        Workstreams:
          tacit ws list
          tacit ws show <name>
          tacit ws new <name> --summary "<one line>" [--background "<text>"] [--conventions "<text>"] [--state "<text>"]
          tacit ws update <name> [--status active|paused|done] [--summary "<one line>"] [--background "<text>"] [--conventions "<text>"] [--state "<text>"] [--log "<what happened>"]

        Persona:
          tacit persona <domain> [--client <name>]

        Transcripts:
          tacit raw search "<query>" [--machine <name>] [--client <name>] [--cwd <text>] [--since <time>] [--until <time>] [--limit <n>]
          tacit raw find "<keywords>" [--machine <name>] [--client <name>] [--cwd <text>] [--since <time>] [--until <time>] [--limit <n>] [--any] [--sort recent|relevance]
          tacit raw list [--machine <name>] [--client <name>] [--month YYYY-MM] [--cwd <text>] [--since <time>] [--limit <n>]
          tacit raw show <id>[#L<from>-<to>] [--from <line>] [--to <line>] [--limit <n>] [--tail <n>] [--tools]

        ## Diagnostics & user commands

        Read-only diagnostics (safe to run directly):
          tacit status [--json]
          tacit probe [embedding|decision] [--json]
          tacit check [--context <path>] [--json]

        State-changing admin commands (ask the user before running on their behalf):
          tacit init [--context <path>] [--raw <path>] [--context-remote <url>] [--raw-remote <url>]
          tacit serve
          tacit restart [--json]
          tacit sync [--repo context|raw|all] [--json]
          tacit raw scan [--client <name>] [--force] [--rescan] [--dry-run] [--json]   # pair with `tacit sync` when switching machines
          tacit raw clear [<id>] [--client <name>] --yes [--json]
          tacit reindex [--json]

        ## Output & exit codes

        - `persona.md`, `workstreams/<name>.md` and `pages/<slug>.md` (including paths printed by `page list`, `page search` and `ws show`) are relative to the context directory shown above.
        - All query, diagnostic and maintenance commands (everything except `init`, `serve`, `guide`, `help`) support `--json` for machine-readable output.
        - Run `tacit <command> --help` for full options and examples.
        - Exit codes: 0 done, 1 failed, refused or check/probe/sync issues found (errors on stderr with `Error:`; diagnostic reports on stdout), 2 usage error.

        """;

    public static string Render(string contextPath, TerminalStyle style)
    {
        var text = Build(contextPath);
        if (!style.Color)
            return text;

        var rendered = new StringBuilder(text.Length + 512);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.StartsWith("# ", StringComparison.Ordinal))
                rendered.Append(style.Bold(line)).Append('\n');
            else if (line.StartsWith("## ", StringComparison.Ordinal))
                rendered.Append(style.Heading(line)).Append('\n');
            else if (line.StartsWith("  tacit ", StringComparison.Ordinal))
                rendered.Append(StyleCommandLine(line, style)).Append('\n');
            else if (line.Length > 0 && !line.StartsWith(' ') && !line.StartsWith('-') && line.EndsWith(':'))
                rendered.Append(style.Bold(line)).Append('\n');
            else
                rendered.Append(line).Append('\n');
        }
        // Split('\n') on a trailing-newline string adds one extra empty element at the end.
        if (rendered.Length > 0 && rendered[^1] == '\n')
            rendered.Length--;
        return rendered.ToString();
    }

    private static string StyleCommandLine(string line, TerminalStyle style)
    {
        var splitAt = line.IndexOfAny(['[', '<', '"']);
        if (splitAt < 0)
            return "  " + style.Accent(line[2..]);
        var head = line[2..splitAt].TrimEnd();
        var tail = line[splitAt..];
        return $"  {style.Accent(head)} {style.Dim(tail)}";
    }
}
