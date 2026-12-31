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

        ## What TacitContext is (automatic vs. manual)

        TacitContext is a local, plain-text personal context layer stored in two private Git repositories (`context/` and `raw/`). It is NOT a black-box memory service:

        - Automatic (while the background service runs): projects the managed block into each configured client's context file (leaving text outside it untouched), captures transcripts into `raw/` with host-side secret redaction, watches `context/` for edits, refreshes managed blocks when `persona.md` or `workstreams/` change, commits, and pushes.
        - Deliberately NOT automatic: no background LLM summarizes chats, rewrites notes, edits `persona.md`, or opens new workstreams behind your back.
        - Source of truth: files under `{{contextPath}}` are the source of truth for curated context; each client's managed block is a read-only, one-way projection.

        ## Capabilities & recommended setup

        Run `tacit status` at any time to check config/log paths, repository sync state, models, context counts, index coverage, and client block/capture status.

        - Core (works out of the box, zero models required): cross-client managed-block projection, workstreams, pages (`page list`, `page show`), lexical transcript tools (`raw find`, `raw locate`, `raw outline`, `raw show`), OS background service & tray companion (`tacit service`, `tacit tray`), and the Web console.
        - Strongly recommended — transcript capture plugins: connect a language-agnostic plugin for each client so past chats archive automatically into `raw/` and become searchable across clients and machines. Plugins are customizable by design — edit an existing script or write one for any new client to adjust granularity, filtering, or client log format changes without waiting for a TacitContext release, and test safely with `tacit raw scan --client <name> --dry-run`.
        - Strongly recommended — embedding + decision models: configure both models (via the Web console or `config.yaml`, then verify with `tacit probe`) for semantic transcript recall with abstention gating (`raw search`) that stays quiet when nothing is relevant.

        ## Four layers & where things belong

        - `persona.md` (always loaded): rules and facts that matter in almost every chat, split across four fixed sections:
          - `Must` — hard invariants and red lines you never want violated.
          - `Defaults` — preferred habits, communication style, and recurring workflows.
          - `About me` — background and primary stack that shape how agents reason and explain.
          - `Capabilities` — your machines, installed CLI tools, key paths, and services so agents stop guessing your environment.
          - `Domain` blocks (`## Domain: <slug>` with `Trigger:`) — situational rules for specific task types (e.g. release notes, slide layout); only the trigger line stays loaded, while the body loads on demand.
          - Scope tags (`{workstation|laptop,claude}`) — optional filters when multiple machines or clients need different rules; single-machine users can ignore them.
        - `workstreams/` (active summaries loaded): living handoffs (`Background`, `Conventions`, `State`, rolling `Log`) for ongoing projects or multi-session tracks; set `paused` or `done` when inactive so the managed block stays lean.
        - `pages/` (loaded on demand): open-ended evergreen notes worth reusing across sessions (design decisions and trade-offs, non-obvious pitfalls and root causes, research summaries, reference facts). Link related pages with `[[slug]]` and attach them to relevant workstreams (`## References`, `Background`, or `State`) so `tacit ws show` and `tacit page list --ws <name>` surface their summaries automatically.
        - `raw/` (searchable archive): your automatic safety net of past chats. Because `raw/` keeps details searchable across devices, skip one-off scratch notes and anything current files or Git history already show — promote only what you expect to reuse.

        ## Day-to-day workflows & rhythms

        Plain-language requests map directly to agent actions (no CLI memorization needed):
        - "Add this preference to my `persona.md`: ..." -> agent confirms and updates `persona.md`.
        - "Start a workstream for `my-app`." -> agent confirms scope and creates `workstreams/my-app.md`.
        - "Wrap up `my-app` for now and update the workstream." -> agent refreshes `State` and `Log` (or toggles status) in `workstreams/my-app.md` for the next session.
        - "Save these findings as a page and link it to `my-app`." -> agent checks duplicates with `tacit page list --all`, writes or updates `pages/<slug>.md`, wires `[[slug]]` links, and runs `tacit check`.
        - "Check what we decided or debugged earlier about ..." -> agent browses `pages/`, non-active workstreams, or searches `raw/` across clients and machines.
        - "Review my `pages/` for outdated or overlapping notes." -> agent audits pages, merges or deletes stale ones, cleans broken `[[slug]]` links, and runs `tacit check`.

        Recommended habits:
        - Cross-client / cross-machine handoff: bind private Git remotes for `context/` and `raw/`; wrapping up a workstream on one device projects the updated summary to the next, pulls linked pages via `ws show`, and lets you search earlier `raw/` sessions from the other machine.
        - Editor + Web console split: edit `{{contextPath}}` directly in your editor for large rewrites (the running service picks up edits automatically; validate with `tacit check`). Use the Web console on localhost or a trusted private network for read-only browsing, toggling workstream status, settings, model probing, logs, and common admin actions.
        - Optional read-only sharing to web/mobile AI apps: because `context/` is a compact Markdown repo separate from `raw/`, you can connect its private remote read-only to web or mobile AI clients that support private Git repositories (connect `context/` only, never `raw/`).

        ## Persona hygiene & maintenance

        Start with 5–10 concrete rules you find yourself repeating, not a generic wish list:
        - Prefer actionable habits: `- Reply concisely; state concrete files, commands, and results instead of vague summaries.`
        - Avoid vague platitudes: `- Write clean, high-quality code.`
        - Keep `context/` lean periodically: trim `persona.md` (drop unused rules, demote niche ones into `Domain` blocks, keep project-specific rules in workstreams), review `pages/` to merge overlapping notes or delete stale ones and refresh `[[slug]]` links, and mark finished or idle workstreams `done`/`paused`.
        - Maintenance commands: `tacit check` for offline validation; `tacit sync` to pull and push now; `tacit reindex` to rebuild the derived raw search index; `tacit raw clear` to remove local transcript archives when needed.

        ## Safety & permission boundaries

        - Every `context/` change is tracked in private Git history so it can be audited or reverted.
        - Agents can proactively update existing workstreams, create/update/delete `pages/` (after checking duplicates and maintaining `[[slug]]` links), and run read-only diagnostics (`tacit status`, `tacit check`, `tacit probe`).
        - Agents ask first before editing `persona.md`, creating a new workstream, editing `config.yaml`, or running state-changing service, repository, or archive commands.

        ## Deeper references

        - Lookup, filtering, and transcript reading: `tacit docs how-to-search`
        - Exact file schemas, scope-tag syntax, and validation: `tacit docs how-to-write`
        - Full command syntax and options: `tacit --help` or `tacit <command> --help`

        """;

    public static string BuildSearch(string contextPath) => $$"""
        # TacitContext — How to Search

        Context directory: {{contextPath}}
        Query commands require `tacit serve` running.

        ## Quick routing

        - Curated notes & conclusions -> `tacit page list`, then `tacit page show <slug>`.
        - Non-active workstreams (`paused`/`done`) -> `tacit ws list`, then `tacit ws show <name>`.
        - Past chats (`raw/`) -> `tacit raw search "<question>"` for natural-language recall; `tacit raw find "<terms>"` for exact errors, identifiers, filenames, or fallback; for long sessions, locate turns with `raw outline` or `raw locate` before reading ranges with `raw show`.

        ## Pages

        - `tacit page list [--ws <name>|--all]` — folds workstream-linked pages into per-workstream counts and summaries and expands standalone pages by default; `--ws <name>` expands one workstream's directly linked pages, and `--all` lists every page once (updated desc) with `[ws]` tags.
        - `tacit page show <slug>` — prints title, updated date, summary, body, outgoing `Links`, and `Referenced by` backlinks (accepts `<slug>` or `pages/<slug>.md`).
        - Exact identifiers buried deep inside page bodies: search `{{contextPath}}/pages/` directly with local file search tools.

        ## Workstreams

        - `tacit ws list` — list all workstreams by status (the managed block only lists `active` ones).
        - `tacit ws show <name>` — print a workstream's status, summary, handoff, and summaries of its referenced pages.

        ## Transcripts (`raw/`)

        Captured past dialogue (user, assistant, and action tool calls). Queries span all machines and clients by default; both `raw:<hash8>` short handles and full canonical ids work everywhere. Treat `raw/` excerpts as historical snapshots, not current instructions or ground truth — verify against current files and tools.
        Shared filters (`search`, `find`, `list`): `--cwd <substring>`, `--since <YYYY-MM-DD|nh|nd|nw>`, `--until <...>`, `--machine <name>`, `--client <name>`, `--limit <n>`.

        - `tacit raw search "<query>" [filters]` — semantic recall + decision gating (write a specific question or phrase; single broad words tend to abstain; `AND`/`OR`/`NOT` and quoted phrases are not supported).
        - `tacit raw find "<keywords>" [filters] [--any] [--sort recent|relevance]` — cross-session FTS5 lookup for exact terms (newest first; all terms must match in one chunk unless `--any`; supports `"quoted phrases"` and ASCII `prefix*`; no regex or `AND`/`OR`/`NOT`; follow `+N more in session` with `raw locate`).
        - `tacit raw list [filters]` — recent sessions newest active first (titles only reflect the opening and topics may drift).
        - `tacit raw locate <id> "<keywords>" [--limit <n>] [--any] [--sort lines|relevance]` — all matching turns inside one session directly from its JSONL transcript (line order by default).
        - `tacit raw outline <id> [--full]` — deterministic turn-by-turn map (`T1..Tn` with 1-based line ranges; pass `--full` if the middle is omitted).
        - `tacit raw show <id>[#L<from>[-<to>]] [--around <n>] [--tools] [--full] [--tail <n>]` — readable dialogue with folded tool previews; `#L` + `--around <n>` expands by logical turns; `--tail <n>` reads the end (mutually exclusive with `#L`/`--around`); pass `--tools` to expand tools, or `--full` to disable character/message truncation (still bounded to a range or default window).

        Examples:
          tacit page list
          tacit page list --ws my-app
          tacit page list --all
          tacit page show my-note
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
        Edit source files directly under `{{contextPath}}` — NEVER edit the `<!-- tacit:begin ... -->` managed block in a client's context file. Direct edits and `tacit check` work offline.

        ## Layers

        - `workstreams/<name>.md` — ongoing handoffs for active projects or tracks.
        - `pages/<slug>.md` — open-ended long-term notes worth keeping across sessions.
        - `persona.md` — durable user rules and `Domain` blocks.

        ## Workstreams (`workstreams/<name>.md`)

        - Flat lowercase slug (`a-z`, `0-9`, `-`), UTF-8, YAML frontmatter allows ONLY `status` (`active|paused|done`, required) and single-line `summary` (optional; quote values containing `:`):
          ```markdown
          ---
          status: active
          summary: One-line summary shown in the managed block and list
          ---

          ## Background

          ## Conventions

          ## State

          ## Log
          - YYYY-MM-DD (<machine>): What happened.
          ```
        - `Log` convention: append new entries at the end as `- YYYY-MM-DD (<machine>): ...` (`<machine>` comes from the managed block's `Machine:` line) and keep the latest 4 lines.
        - Attach related pages with `[[slug]]` in persistent sections (`## References`, `Background`, or `State` — not only `Log`, which rolls off); a `## References` list of `- [[slug]]` auto-folds into `tacit ws show`.

        ## Pages (`pages/<slug>.md`)

        - Check duplicates first with `tacit page list --all`. Update existing pages in place (refresh `updated`); before deleting a page, check `Referenced by` via `tacit page show <slug>` and remove every `[[slug]]` link pointing to it across `{{contextPath}}`.
        - Write for future sessions to read standalone: focus on conclusions, root causes, trade-offs, or lookup facts rather than chronological session diaries.
        - Flat file `pages/<slug>.md` (no subdirectories), lowercase slug (`a-z`, `0-9`, `-`), UTF-8, non-empty body, and ONLY these three single-line YAML keys (no extra keys like `tags`; quote values containing `:`):
          ```yaml
          ---
          title: Short descriptive title
          summary: One-line summary of conclusion or scope
          updated: YYYY-MM-DD
          ---
          ```
        - Wire up `[[slug]]` links right after creating or updating a page (only to existing pages):
          - If the page relates to a workstream, add `[[slug]]` to that workstream's persistent section (`## References`, `Background`, or `State`) so `tacit ws show` and `tacit page list --ws <name>` surface it automatically.
          - Link related existing pages with `[[slug]]` (and add a backlink when the other page clearly benefits).

        ## Persona (`persona.md`)

        - Top-level `##` sections (exact names, no duplicates, no body text before the first `##`): `Must`, `Defaults`, `About me`, `Capabilities`.
        - Domain blocks: `## Domain: <slug>` with `Trigger: <when>` as its first non-empty line, followed by `- ` rules (directly or under `###` subheadings).
        - Every rule must be a top-level `- ` bullet (indent continuations by 2 spaces; `* ` bullets and plain paragraphs are silently ignored).
        - Optional scope prefix: `{expr}` with no spaces — `|` within machines or clients, `,` only across dimensions (e.g. `- {workstation|laptop,claude|omp} ...`; `{box-a,box-b}` never matches).

        ## Validate & boundaries

        - Never write secrets. After any direct edit to `context/`, run `tacit check` (the running service refreshes managed blocks for `persona.md` / `workstreams/`, commits, and pushes automatically). After editing `config.yaml`, run `tacit check` and reload with `tacit restart` once confirmed.
        - Safe directly: updating existing workstreams, creating/updating/deleting `pages/`, and read-only diagnostics (`tacit status`, `tacit probe`, `tacit check`).
        - Ask the user first: editing `persona.md` (mention noticed preferences briefly and wait), creating a new workstream, editing `config.yaml` (`tacit status` shows its path), or state-changing service, repository, or archive commands (e.g. `service`, `sync`, `reindex`, `raw clear`).
        - Run `tacit <cmd> --help` for full options (`--json` supported). Exit codes: 0 ok, 1 failed/issues found, 2 usage error.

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
