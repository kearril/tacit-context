using System.Text;
using TacitContext.Core;
using TacitContext.Core.Settings;

namespace TacitContext.Cli;

/// <summary>
/// Built-in offline reference docs printed by `tacit docs how-to-use`, `tacit docs how-to-search`, and
/// `tacit docs how-to-write`.
/// </summary>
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

    public static string BuildHowToUse(string contextPath) => $$"""
        # TacitContext — How to Use

        Context directory: {{contextPath}}
        Audience: AI agent helping a human understand and use TacitContext day to day.

        ## How to explain this to the user

        - Answer in the user's language and focus on what they actually asked instead of dumping this whole guide.
        - End with one concrete next step the user can try right now (for example, drafting their first 5 `persona.md` rules or saving a recent fix as a `page`).

        ## What happens automatically vs. what does not

        TacitContext is a local, plain-text personal context layer stored in private Git repositories. It is NOT a black-box memory service:

        - Automatic (while `tacit serve` runs): projects the managed block into each configured client's context file, captures transcripts into `raw/` with credential redaction, watches `context/` for edits, reindexes, commits, and pushes.
        - Deliberately NOT automatic: no background LLM summarizes your chats, rewrites your notes, edits `persona.md`, or opens new workstreams behind your back.

        ## First-time readiness check

        - Run `tacit status` to check whether the service, clients, and models are ready.
        - If not set up yet: run `tacit init`, start `tacit serve`, then configure clients and models in the Web console (`http://127.0.0.1:18888/ui/settings`).
        - The Web console is for settings, logs, capture status, and read-only browsing; edit note text in your editor or through an agent.
        - Even without embedding/decision models configured, managed-block projection, workstreams, pages, and lexical transcript tools (`raw find`, `raw locate`, `raw outline`, `raw show`) work immediately.

        ## Source of truth vs. managed blocks

        - Files under `{{contextPath}}` are the only source of truth.
        - The `<!-- tacit:begin ... -->` ... `<!-- tacit:end -->` block inside each client's context file is a read-only, one-way projection. Never edit inside it; text outside it stays untouched.
        - When you have multiple machines or clients with different rules, scope tags like `{workstation|laptop,claude}` project only the matching rules into each file. Single-machine users can ignore scope tags.

        ## Where to put things (by lifetime, not jargon)

        - Rules, preferences, or tools that matter in almost every chat -> `persona.md` (always loaded).
        - Situational rules needed only for specific tasks -> a `Domain` block in `persona.md` (only its trigger line stays loaded; the body loads on demand).
        - Multi-session work you need to pick up later -> `workstreams/` (`active` summaries stay loaded; set `paused` or `done` when you stop so the block stays lean).
        - Settled decisions, root causes, and lookup facts -> `pages/` (flat Markdown notes; update in place or delete when outdated).
        - Details from past chats you did not save -> leave them in `raw/`; ask the agent to search or read them when needed.

        Anti-bloat rule: skip one-off task notes and anything current code or Git history already tells you.

        ## Day-to-day workflow (no CLI memorization needed)

        Talk to your agent in plain language — it runs the right commands or edits files for you:

        - "Add this preference to my `persona.md`: ..." -> agent proposes/waits for your confirmation, then edits `persona.md`.
        - "Save this root cause and fix as a page." -> agent checks for duplicates, writes or updates `pages/<slug>.md`, links related pages, and runs `tacit check`.
        - "We're pausing `my-app`; update the workstream state and log." -> agent updates progress for your next session or another client.
        - "Check if we already solved that timeout issue in `my-app`." -> agent searches `pages/` or `raw/` and reads only the relevant turn range.

        Use your text editor directly when reorganizing `persona.md` or refining long notes; after manual edits, run `tacit check` (the running service commits and syncs automatically after a short quiet period). If you use multiple machines, attach private Git remotes so both `context/` and `raw/` stay in sync.

        ## Writing a good `persona.md`

        Start with 5–10 concrete rules you find yourself repeating to AI agents, not a wish list.

        - Prefer actionable habits: `- Reply concisely in plain English; show concrete commands and results instead of vague summaries.`
        - Avoid vague platitudes: `- Write clean, high-quality code.`
        - Move niche instructions out of `Must`/`Defaults` into a `Domain` block (for example, release-note formatting or slide layout) so they do not crowd unrelated chats.
        - Keep project-specific temporary constraints inside that project's workstream, not in `persona.md`.

        ## Safety and permission boundaries

        - Secret scanning and redaction guard both `context/` writes and `raw/` captures; private Git history lets you review or revert any change.
        - Agents can proactively save/update evergreen `pages/` after checking for duplicates, and may run read-only diagnostics (`tacit status`, `tacit check`, `tacit probe`).
        - Agents should ask first before editing `persona.md`, creating a new workstream, or running state-changing admin commands (`init`, `serve`, `restart`, `sync`, `raw scan`, `raw clear`, `reindex`).

        ## Deeper references (for agents)

        - For search, filtering, and reading rules, run `tacit docs how-to-search`.
        - For exact file schemas, scope-tag syntax, and validation rules, run `tacit docs how-to-write`.
        - For command syntax and options, run `tacit --help` or `tacit <command> --help`.

        """;

    public static string BuildSearch(string contextPath) => $$"""
        # TacitContext — How to Search

        Context directory: {{contextPath}}
        Relative `pages/<slug>.md` paths in command output resolve under this directory. Needs `tacit serve` running.

        ## Pages (curated evergreen notes)

        - `tacit page list [--limit <n>] [--verbose]` — ordered by `updated` desc; add `--verbose` to include line counts and one-line summaries (fast, model-free overview).
        - `tacit page search "<query>" [--limit <n>]` — for natural-language questions or vague recall (semantic recall + decision model gating; write a specific question or phrase with key identifiers — single broad words tend to abstain; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit page show <slug>` — print page body (`<slug>` or `pages/<slug>.md`).

        ## Workstreams (`paused` / `done` history)

        - `tacit ws list` / `tacit ws show <name>` — the managed block only lists `active` workstreams; use `ws list` to find `paused` or `done` ones, then `ws show` to read their handoff and referenced page summaries.

        ## Transcripts (`raw/`, captured dialogue)

        - Handles: `raw search`, `raw find` and `raw list` display deterministic 8-char hex short handles (`raw:<hash8>`, auto-extended on prefix collision) with `machine/client` in metadata. Pass either `raw:<hash8>` (`>=6` hex chars) or the full canonical `raw:<machine>/<client>/<YYYY-MM>/<session>` to `raw outline`, `raw locate`, `raw show` and `raw clear`.
        - `tacit raw search "<query>"` — for natural-language questions or vague recall (semantic recall + decision model gating; cards show decision confidence % and chunk-level local date; write a specific question or phrase with key identifiers — single broad words tend to abstain; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit raw find "<keywords>"` — cross-session zero-model FTS5 lookup (newest sessions first; `--sort relevance` for weighted BM25). Space-separated terms must all match within the same chunk (dialogue, header or bounded tool summaries) unless `--any` is set; `"quoted phrases"` match adjacent terms and unquoted `prefix*` matches ASCII prefixes (≥2 chars); no regex or `AND`/`OR`/`NOT`. Tool-summary hits show `Tool: ...` inline. Cards note `+N more in session` when a session has multiple hits — follow up with `tacit raw locate <id> "<keywords>"`.
        - `tacit raw list` — list recent sessions newest active first (default 20; `--month YYYY-MM` also available) for timeline checks or getting session ids; titles only reflect the opening and topics may drift, so use `raw search`/`raw find` for content.
        - `tacit raw outline <id> [--full]` — deterministic turn-by-turn session map (`T1..Tn` with line ranges; sessions >40 turns show first 10 and last 20 unless `--full` is passed).
        - `tacit raw locate <id> "<keywords>" [--any] [--sort lines|relevance] [--limit <n>]` — zero-model FTS5 lookup inside one session, listing matching chunks without deduplication (line order by default, `--sort relevance` for weighted BM25, up to `--limit`, default 10).
        - `tacit raw show <id>[#L<from>-<to>]` — progressive dialogue reader with folded tool previews and a default 12,000-character budget (messages >3,500 chars are head/tail trimmed unless `--full` or an exact single line `#L42` is requested). Header shows both `raw:<hash8>` and full canonical id. Use `--around <n>` with `#L` to expand by logical turns across tool runs, `--tools` to expand folded tools, or `--tail <n>` for the end.

        ## Filtering `raw` (`search`, `find`, `list`)

        - Filters: `--cwd <substring>`, `--since <YYYY-MM-DD|nh|nd|nw>`, `--until <...>`, `--machine <name>`, `--client <name>`, `--limit <n>`.

        Examples:
          tacit page list --verbose
          tacit page search "connection pool timeout"
          tacit raw search "why did we move capture to plugins" --cwd my-app --since 30d
          tacit raw find "migrat* busy_timeout" --cwd my-app --since 14d
          tacit raw outline raw:a3f9c20b
          tacit raw locate raw:a3f9c20b "busy_timeout"
          tacit raw show raw:a3f9c20b#L40-52 --around 1 --tools

        All query commands support `--json`. Run `tacit <cmd> --help` for full options.

        """;

    public static string BuildWrite(string contextPath) => $$"""
        # TacitContext — How to Write

        Context directory: {{contextPath}}
        All editable files (`persona.md`, `workstreams/<name>.md`, `pages/<slug>.md`) live here. `tacit ws` and lookup commands need `tacit serve` running; direct file edits and `tacit check` work offline.

        ## Layers & boundaries

        - `workstreams/<name>.md` — ongoing handoffs (`Background`, `Conventions`, `State`, rolling 4-entry `Log`; status `active|paused|done`). Ask the user before creating a new workstream.
        - `pages/<slug>.md` — evergreen notes (decisions, root causes, non-obvious facts; skip what code or git already shows). Create, edit or delete directly with file tools.
        - `persona.md` — durable user rules and domain blocks. Edit directly only when the user asks or agrees.

        ## Workstreams (`tacit ws`)

        - `tacit ws new <name> --summary "<one line>" [--background ...] [--conventions ...] [--state ...]`
        - `tacit ws update <name> [--status active|paused|done] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log "<what happened>"]`
        - Semantics: `--background`, `--conventions` and `--state` replace their entire section; `--log` appends a dated, machine-signed line (latest 4 kept). Pass `--confirm-no-secret` on false-positive secret refusals.
        - Direct edits (`workstreams/<name>.md`): prefer editing the file directly (or read via `tacit ws show` first) for small in-place edits, adding `[[slug]]` links, or custom sections so `--state` does not overwrite existing content. YAML frontmatter allows only two keys: `status` (`active|paused|done`) and single-line `summary`. A `## References` section of pure `- [[slug]]` bullets is auto-folded into `tacit ws show`'s summary footer.

        ## Pages (`pages/<slug>.md`)

        - Check duplicates first with `tacit page list --verbose` or `tacit page search "<query>"`. Update outdated pages in place (refreshing `updated`) or delete them.
        - Flat lowercase slug (`a-z`, `0-9`, `-`), UTF-8 Markdown, non-empty body, and only these three single-line YAML frontmatter keys (no extra keys such as `tags`; quote values containing `:`):
          ```yaml
          ---
          title: Short descriptive title
          summary: One-line summary of conclusion or scope
          updated: YYYY-MM-DD
          ---
          ```
        - Cross-linking: link related pages with `[[slug]]` right away (never link to a missing page), and place `[[slug]]` in any related workstream's persistent section (`Background`, `State`, or `## References` — not only rolling `Log`) so `tacit ws show` and the graph surface it.

        ## Persona (`persona.md`)

        - Global `##` sections (exact names, no duplicates; no body text before the first `##`): `Must`, `Defaults`, `About me`, `Capabilities`.
        - Domain blocks: `## Domain: <slug>` + non-empty `Trigger: <when>` + `### Must|Defaults|About me|Capabilities`.
        - Rule syntax: every rule must be a top-level `- ` bullet (indent continuation lines by 2 spaces; `* ` bullets or plain paragraphs are silently ignored). Keep bullets self-contained.
        - Optional scope prefix: `{expr}` with no spaces inside braces — use `|` between multiple machines or multiple clients, and `,` only to intersect dimensions (e.g. `- {workstation|laptop,claude|omp} ...`; `{box-a,box-b}` never matches).

        ## Validation & admin boundaries

        - Keep all context files free of secrets. After any direct edit to `pages/`, `persona.md` or `workstreams/`, run `tacit check` (the running service reindexes, refreshes managed blocks, commits and pushes after a short quiet period).
        - Read-only diagnostics (safe directly): `tacit status`, `tacit probe`, `tacit check`.
        - State-changing admin commands (ask the user first): `init`, `serve`, `restart`, `sync`, `raw scan`, `raw clear`, `reindex`.
        - Run `tacit <cmd> --help` for full options (`--json` supported on query, write and diagnostic commands). Exit codes: 0 ok, 1 failed/refused/issues found, 2 usage error.

        """;

    public static string RenderHowToUse(string contextPath, TerminalStyle style) => Render(BuildHowToUse(contextPath), style);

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
