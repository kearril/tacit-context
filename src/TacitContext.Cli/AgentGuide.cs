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
        - End with one concrete next step the user can try right now (for example, drafting their first 5 `persona.md` rules, starting a workstream for an ongoing effort, or saving a note as a `page`).

        ## What happens automatically vs. what does not

        TacitContext is a local, plain-text personal context layer stored in private Git repositories. It is NOT a black-box memory service:

        - Automatic (while `tacit serve` runs): projects the managed block into each configured client's context file, captures transcripts into `raw/` with credential redaction, watches `context/` for edits, reindexes, commits, and pushes.
        - Deliberately NOT automatic: no background LLM summarizes your chats, rewrites your notes, edits `persona.md`, or opens new workstreams behind your back.

        ## First-time readiness check

        - Run `tacit status` to check whether the service, clients, and models are ready.
        - If not set up yet: run `tacit init`, start `tacit serve`, then configure clients (including capture plugins) and models either in the Web console (default `http://127.0.0.1:18888/ui/settings`, or the port shown by `tacit status` / `config.yaml`) or by asking an agent to edit `config.yaml` directly (reload with `tacit restart` — changing `server.port` requires restarting `tacit serve` — and verify with `tacit probe`).
        - The Web console (accessible on localhost or trusted private networks such as LAN/Tailscale) provides read-only browsing, a `[[slug]]` link graph, one-click workstream status toggles, settings and model probing, logs, and common admin actions (sync, capture scan, reindex); edit note text in your editor or through an agent.
        - Even without embedding/decision models configured, managed-block projection, workstreams, pages, and lexical transcript tools (`raw find`, `raw locate`, `raw outline`, `raw show`) work immediately.

        ## Source of truth vs. managed blocks

        - Files under `{{contextPath}}` are the only source of truth.
        - The `<!-- tacit:begin ... -->` ... `<!-- tacit:end -->` block inside each client's context file is a read-only, one-way projection. Never edit inside it; text outside it stays untouched.
        - When you have multiple machines or clients with different rules, scope tags like `{workstation|laptop,claude}` project only the matching rules into each file. Single-machine users can ignore scope tags.

        ## Where to put things (by lifetime, not jargon)

        - Rules, preferences, or tools that matter in almost every chat -> `persona.md` (always loaded).
        - Situational rules needed only for specific tasks -> a `Domain` block in `persona.md` (only its trigger line stays loaded; the body loads on demand).
        - Ongoing projects, research tracks, or multi-session efforts you need to pick up across chats, clients, or machines -> `workstreams/`. Open a new workstream when an effort will span multiple sessions and needs living handoff state (`Background`, `Conventions`, `State`, rolling `Log`). Only `active` summaries stay loaded; set `paused` or `done` when you stop so the block stays lean.
        - Anything else you want to remember long-term -> `pages/`. Pages are open-ended: store any topic worth keeping across sessions (decisions, research notes, reference facts, lessons learned, personal checklists) as flat Markdown with `[[slug]]` links; update in place or delete when outdated.
        - Details from past chats you did not save -> leave them in `raw/`; ask the agent to search or read them when needed.

        Anti-bloat rule: skip one-off scratch notes and anything current files or Git history already tell you.

        ## Day-to-day workflow (no CLI memorization needed)

        Talk to your agent in plain language — it runs the right commands or edits files for you:

        - "Add this preference to my `persona.md`: ..." -> agent proposes/waits for your confirmation, then edits `persona.md`.
        - "Start a workstream for `my-app` (or this ongoing topic)." -> agent confirms the scope and creates `workstreams/<name>.md` to track context and handoff state.
        - "Wrap up `my-app` for now and update the workstream." -> agent updates `State` and `Log` (or sets `paused`/`done`) for your next session or another client.
        - "Save these findings / notes as a page." -> agent checks for duplicates, writes or updates `pages/<slug>.md`, links related pages, and runs `tacit check`.
        - "Check what we decided or discussed earlier about ..." -> agent searches `pages/`, non-active workstreams, or `raw/` transcripts across clients and machines and reads only the relevant part.
        - "Review my `pages/` for outdated or overlapping notes and clean them up." -> agent lists pages, proposes merges or deletions, removes stale `[[slug]]` links, and runs `tacit check`.

        Switching between clients or machines works seamlessly: the managed block projects your persona and active workstreams into every configured client, and attaching private Git remotes keeps `context/` and `raw/` synced across devices. Use your text editor directly whenever you want to reorganize `persona.md` or refine long notes, then run `tacit check` (the running service commits and syncs automatically after a short quiet period).

        ## Writing a good `persona.md`

        Start with 5–10 concrete rules you find yourself repeating to AI agents, not a wish list.

        - Prefer actionable habits: `- Reply concisely in plain English; show concrete commands and results instead of vague summaries.`
        - Avoid vague platitudes: `- Write clean, high-quality code.`
        - Move niche instructions out of `Must`/`Defaults` into a `Domain` block (for example, release-note formatting or slide layout) so they do not crowd unrelated chats.
        - Keep effort-specific temporary constraints inside that effort's workstream, not in `persona.md`.

        ## Keeping context lean (maintenance)

        - Prune and merge `pages/`: delete outdated pages (removing any `[[slug]]` links pointing to them) and merge overlapping notes, then run `tacit check` to verify links and format.
        - Archive finished workstreams: switch inactive efforts to `paused` or `done` (via an agent or the Web console) so only active summaries stay in the managed block.
        - Trim `persona.md` periodically: drop rules you no longer need and demote situational rules into `Domain` blocks.
        - Health and cleanup: use `tacit status`, `tacit check`, or the Web console to inspect sync, capture, and logs; use `tacit raw clear` to remove local transcript archives or `tacit reindex` to rebuild the derived search index when needed.

        ## Transcript capture plugins (recommended)

        - Recommended: enable a capture plugin for each client so past chats are automatically archived into `raw/` (with host-side credential redaction) and searchable across clients and machines.
        - Reference plugins for common clients are available in the repository (zero third-party dependencies, not bundled with the binary); by default they capture session metadata (`title`, `cwd`), `user`/`assistant` dialogue, and action tool calls while skipping subagents, thinking blocks, read-only probes, and bulky tool output.
        - Customizable by design: edit a plugin script — or ask an agent to write or tailor one — to change capture granularity, adjust filtering rules, or support a new client. The host still enforces validation and secret redaction on every captured session.
        - Configure plugins in the Web console or `config.yaml`, and test changes safely with `tacit raw scan --client <name> --dry-run`.

        ## Safety and permission boundaries

        - Secret scanning and redaction guard both `context/` writes and `raw/` captures; private Git history lets you review or revert any change.
        - Agents can proactively update existing workstreams as work progresses, save or update `pages/` after checking for duplicates, and run read-only diagnostics (`tacit status`, `tacit check`, `tacit probe`).
        - Agents should ask first before editing `persona.md`, creating a new workstream, editing `config.yaml`, or running state-changing admin commands (`init`, `serve`, `restart`, `sync`, `raw scan`, `raw clear`, `reindex`).

        ## Deeper references (for agents)

        - For search, filtering, and reading rules, run `tacit docs how-to-search`.
        - For exact file schemas, scope-tag syntax, and validation rules, run `tacit docs how-to-write`.
        - For command syntax and options, run `tacit --help` or `tacit <command> --help`.

        """;

    public static string BuildSearch(string contextPath) => $$"""
        # TacitContext — How to Search

        Context directory: {{contextPath}}
        Relative `pages/<slug>.md` paths resolve under this directory. Query commands require `tacit serve` running.

        ## Pages

        Curated evergreen notes on any topic worth keeping across sessions (decisions, research, reference facts, lessons learned).

        - `tacit page search "<query>" [--limit <n>]` — semantic recall + decision gating for natural-language questions and body details (write a specific question or phrase; single broad words tend to abstain; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit page list [--limit <n>] [--verbose]` — ordered by `updated` desc; `--verbose` adds line counts and one-line summaries for browsing all pages or fallback.
        - `tacit page show <slug>` — print full page (`<slug>` or `pages/<slug>.md`).

        ## Workstreams

        Multi-session project and effort handoffs (background, conventions, state, recent log, and linked pages). The managed block only lists `active` workstreams; use `ws list` to find `paused`/`done` ones.

        - `tacit ws list` / `tacit ws show <name>` — list all workstreams by status and read handoffs plus referenced page summaries.

        ## Transcripts (`raw/`)

        Captured past dialogue (user, assistant, and action tool calls) for details, errors, or discussions not saved as notes. Queries span all machines and clients by default; both `raw:<hash8>` short handles and full canonical ids work everywhere.
        Shared filters (`search`, `find`, `list`): `--cwd <substring>`, `--since <YYYY-MM-DD|nh|nd|nw>`, `--until <...>`, `--machine <name>`, `--client <name>`, `--limit <n>`.

        - `tacit raw search "<query>" [filters]` — semantic recall + decision gating for natural-language recall (cards show confidence %, chunk-level local date, and optional `Also: #L...` for a second hit in the same session; write a specific question; no `AND`/`OR`/`NOT` or quoted phrases).
        - `tacit raw find "<keywords>" [filters] [--any] [--sort recent|relevance]` — cross-session FTS5 lookup for exact identifiers, error strings, filenames, or fallback (newest first; all terms must match in one chunk unless `--any`; supports `"quoted phrases"` and ASCII `prefix*`; no regex or `AND`/`OR`/`NOT`; tool hits show `Tool: ...`; follow `+N more in session` with `raw locate`).
        - `tacit raw list [filters] [--month YYYY-MM]` — recent sessions newest active first (default 20; titles only reflect the opening and topics may drift).
        - `tacit raw locate <id> "<keywords>" [--any] [--sort lines|relevance]` — all matching chunks inside one session without deduplication (line order by default, up to `--limit`, default 10).
        - `tacit raw outline <id> [--full]` — deterministic turn-by-turn map (`T1..Tn` with 1-based line ranges; sessions >40 turns trim the middle unless `--full`).
        - `tacit raw show <id>[#L<from>-<to>] [--around <n>] [--tools] [--full] [--tail <n>]` — readable dialogue with folded tool previews and a 12,000-char default budget (messages >3,500 chars are head/tail trimmed unless `--full` or an exact single line `#L42`); `#L` + `--around <n>` expands by logical turns across tool runs.

        Examples:
          tacit page search "connection pool timeout"
          tacit page list --verbose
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
        Edit source files here — NEVER edit the `<!-- tacit:begin ... -->` managed block in a client's context file. Direct edits and `tacit check` work offline; `tacit ws` needs `tacit serve` running.

        ## Layers

        - `workstreams/<name>.md` — ongoing handoffs (`Background`, `Conventions`, `State`, rolling 4-entry `Log`; `active|paused|done`).
        - `pages/<slug>.md` — open-ended long-term notes on any topic worth keeping across sessions (skip what current files or Git history already show, and one-off scratch details).
        - `persona.md` — durable user rules and `Domain` blocks.

        ## Workstreams (`workstreams/<name>.md`)

        - `tacit ws` commits atomically; `--background`, `--conventions`, and `--state` REPLACE their entire section, while `--log` appends a dated line (latest 4 kept). Pass `--confirm-no-secret` only on a verified false positive.
        - For small in-place edits, adding `[[slug]]` links, or custom sections, edit the file directly (or read via `tacit ws show <name>` first).
          tacit ws new <name> --summary "<one line>" [--background ...] [--conventions ...] [--state ...]
          tacit ws update <name> [--status active|paused|done] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log "<what happened>"]
        - Direct-edit rules: flat lowercase slug (`a-z`, `0-9`, `-`), YAML frontmatter allows only `status` and single-line `summary`; a `## References` list of `- [[slug]]` auto-folds into `tacit ws show`.

        ## Pages (`pages/<slug>.md`)

        - Check duplicates first (`tacit page search "<query>"` or `tacit page list --verbose`). Update existing pages in place (refresh `updated`); before deleting a page, remove any `[[slug]]` links pointing to it across `{{contextPath}}`.
        - Flat file `pages/<slug>.md` (no subdirectories), lowercase slug (`a-z`, `0-9`, `-`), UTF-8, non-empty body, and ONLY these three single-line YAML keys (no extra keys like `tags`; quote values containing `:`):
          ```yaml
          ---
          title: Short descriptive title
          summary: One-line summary of conclusion or scope
          updated: YYYY-MM-DD
          ---
          ```
        - Link related existing pages with `[[slug]]` (never to a missing page); place `[[slug]]` in a workstream's persistent section (`Background`, `State`, or `## References`, not only `Log`).

        ## Persona (`persona.md`)

        - Top-level `##` sections (exact names, no duplicates, no body text before the first `##`): `Must`, `Defaults`, `About me`, `Capabilities`.
        - Domain blocks: `## Domain: <slug>` with `Trigger: <when>` as its first non-empty line, followed by `- ` rules (directly or under `###` subheadings).
        - Every rule must be a top-level `- ` bullet (indent continuations by 2 spaces; `* ` bullets and plain paragraphs are silently ignored).
        - Optional scope prefix: `{expr}` with no spaces — `|` within machines or clients, `,` only across dimensions (e.g. `- {workstation|laptop,claude|omp} ...`; `{box-a,box-b}` never matches).

        ## Validate & boundaries

        - Never write secrets. After any direct edit to `context/` or `config.yaml`, run `tacit check` (the running service reindexes, refreshes managed blocks, commits, and pushes context edits automatically).
        - Safe directly: updating existing workstreams, creating/updating/deleting `pages/`, and read-only diagnostics (`tacit status`, `tacit probe`, `tacit check`).
        - Ask the user first: editing `persona.md` (mention noticed preferences briefly and wait), creating a new workstream, editing `config.yaml` (`tacit status` shows its path; changing `server.port` requires restarting `tacit serve`), or state-changing admin commands (`init`, `serve`, `restart`, `sync`, `raw scan`, `raw clear`, `reindex`).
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
