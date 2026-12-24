using System.Text;
using TacitContext.Core;
using TacitContext.Core.Settings;

namespace TacitContext.Cli;

/// <summary>What `tacit guide search` and `tacit guide write` print: concise offline references for agents.</summary>
internal static class AgentGuide
{
    public static string ResolveContextPath(TacitOptions options)
    {
        try
        {
            return Path.GetFullPath(SettingsLoader.ContextPath(options));
        }
        catch (Exception e) when (e is TacitException or IOException or UnauthorizedAccessException)
        {
            return Path.GetFullPath(Path.Combine(options.TacitHome, "context"));
        }
    }

    public static string BuildSearch(string contextPath) => $$"""
        # TacitContext — Search Reference

        Context directory: {{contextPath}}
        Relative `pages/<slug>.md` paths in command output resolve under this directory. Needs `tacit serve` running.

        ## Pages (curated evergreen notes)

        - `tacit page list [--limit <n>] [--verbose]` — ordered by `updated` desc; useful for scanning titles directly.
        - `tacit page search "<query>" [--limit <n>]` — hybrid recall + decision model gating (judges query as a question; single broad words tend to abstain; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit page show <slug>` — print page body (`<slug>` or `pages/<slug>.md`).

        ## Workstreams (`paused` / `done` history)

        - `tacit ws list` / `tacit ws show <name>` — the managed block only lists `active` workstreams; use `ws list` to find `paused` or `done` ones, then `ws show` to read their handoff and referenced page summaries.

        ## Transcripts (`raw/`, captured dialogue)

        - `tacit raw search "<query>"` — hybrid semantic recall + decision model gating (write a specific question or phrase with key identifiers; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit raw find "<keywords>"` — zero-model FTS5, newest sessions first (`--sort relevance` for BM25). Space-separated terms must all match within the same chunk (including session title, project and folded tool summaries) unless `--any` is set; `"quoted phrases"` match adjacent terms; no regex or `AND`/`OR`/`NOT`.
        - `tacit raw list` — list sessions newest active first (`--month YYYY-MM` also available).
        - `tacit raw show <id>[#L<from>-<to>]` — readable dialogue with consecutive tool calls folded; add `--tools` to expand folded tools (especially when `raw find` matched a tool summary not visible in the excerpt) or `--tail <n>` for the end.

        ## Filtering `raw` (`search`, `find`, `list`)

        - Filters: `--cwd <substring>`, `--since <YYYY-MM-DD|nh|nd|nw>`, `--until <...>` (`search`/`find`), `--machine <name>`, `--client <name>`, `--limit <n>`.

        Examples:
          tacit page search "connection pool timeout"
          tacit raw search "why did we move capture to plugins" --cwd my-app --since 30d
          tacit raw find "sqlite busy" --cwd my-app --since 14d
          tacit raw find '"connection refused" port' --any --sort relevance
          tacit raw show raw:workstation/claude/2026-12/s1#L40-52 --tools

        All query commands support `--json`. Run `tacit <cmd> --help` for full options.

        """;

    public static string BuildWrite(string contextPath) => $$"""
        # TacitContext — Write Reference

        Context directory: {{contextPath}}
        All editable files (`persona.md`, `workstreams/<name>.md`, `pages/<slug>.md`) live inside this directory.

        ## Layers & boundaries

        - `workstreams/<name>.md` — ongoing handoffs (`Background`, `Conventions`, `State`, rolling 4-entry `Log`; status `active|paused|done`). Ask the user before creating a new workstream.
        - `pages/<slug>.md` — evergreen notes (decisions, root causes, non-obvious facts; skip what code or git already shows). Create, edit or delete directly with file tools.
        - `persona.md` — durable user rules and domain blocks. Edit directly only when the user asks or agrees; otherwise mention a lasting preference briefly and wait for confirmation.

        ## Workstreams (`tacit ws`)

        - `tacit ws new <name> --summary "<one line>" [--background ...] [--conventions ...] [--state ...]`
        - `tacit ws update <name> [--status active|paused|done] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log "<what happened>"]`
        - Semantics: `--background`, `--conventions` and `--state` replace their entire section; `--log` appends a dated, machine-signed line (latest 4 kept). Pass `--confirm-no-secret` on false-positive secret refusals.
        - Fine edits or custom sections: edit `workstreams/<name>.md` directly and run `tacit check`. Link related pages with `[[slug]]` in a persistent section (`Background`, `State` or `## References`, not only `Log`) so `tacit ws show` and the graph surface them.

        ## Pages (`pages/<slug>.md`)

        - Check duplicates first with `tacit page list` or `tacit page search "<query>"`. Update outdated pages in place (refreshing `updated`) or delete them.
        - Flat lowercase slug (`a-z`, `0-9`, `-`), UTF-8 Markdown, non-empty body, three required YAML frontmatter keys:
          ```yaml
          ---
          title: Short descriptive title
          summary: One-line summary of conclusion or scope
          updated: YYYY-MM-DD
          ---
          ```
        - Link related pages with `[[slug]]` right away (never link to a missing page), and add `[[slug]]` to any related workstream's persistent section.

        ## Persona (`persona.md`)

        - Global `##` sections (exact names, no duplicates): `Must`, `Defaults`, `About me`, `Capabilities`.
        - Domain blocks: `## Domain: <slug>` + non-empty `Trigger: <when>` + `### Must|Defaults|About me|Capabilities`.
        - Optional bullet scope prefix: `{expr}` (`,` = AND, `|` = OR, e.g. `- {workstation,claude|omp} ...`). Keep bullets self-contained.

        ## Validation & admin boundaries

        - Keep all context files free of secrets. After any direct edit to `pages/`, `persona.md` or `workstreams/`, run `tacit check` (the running service reindexes, refreshes managed blocks, commits and pushes after a short quiet period).
        - Read-only diagnostics (safe directly): `tacit status`, `tacit probe`, `tacit check`.
        - State-changing admin commands (ask the user first): `init`, `serve`, `restart`, `sync`, `raw scan`, `raw clear`, `reindex`.
        - Run `tacit <cmd> --help` for full options (`--json` supported on query, write and diagnostic commands). Exit codes: 0 ok, 1 failed/refused/issues found, 2 usage error.

        """;

    public static string RenderSearch(string contextPath, TerminalStyle style) => Render(BuildSearch(contextPath), style);

    public static string RenderWrite(string contextPath, TerminalStyle style) => Render(BuildWrite(contextPath), style);

    private static string Render(string text, TerminalStyle style)
    {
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
        var splitAt = line.IndexOfAny(['[', '<', '"', '\'']);
        if (splitAt < 0)
            return "  " + style.Accent(line[2..]);
        var head = line[2..splitAt].TrimEnd();
        var tail = line[splitAt..];
        return $"  {style.Accent(head)} {style.Dim(tail)}";
    }
}
