using System.Text;
using TacitContext.Core;

namespace TacitContext.Cli;

internal sealed record HelpArg(string Name, string Description);

internal sealed record HelpOption(
    string Name,
    string? Placeholder,
    string Description,
    bool Required = false,
    string? Default = null)
{
    public bool IsFlag => Placeholder is null;
}

internal sealed record HelpCommand(
    string Name,
    string Summary,
    string Description,
    string Usage,
    IReadOnlyList<HelpArg> Arguments,
    IReadOnlyList<HelpOption> Options,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string>? Notes = null,
    bool RequiresArguments = false);

internal sealed record HelpGroup(
    string Name,
    string Description,
    IReadOnlyList<string> Subcommands,
    IReadOnlyList<string>? SharedFilterNames = null,
    IReadOnlyList<string>? SharedFilterSubcommands = null,
    string? SharedFilterNote = null);

/// <summary>
/// Single source of truth for CLI command discovery, canonical command names, and two-level help rendering
/// (flat root overview with signatures, group overview with options, and detailed subcommand help).
/// </summary>
internal static class CliHelp
{
    private static readonly HelpOption JsonOption = new("--json", null, "Print raw JSON from the service");
    private static readonly HelpOption OfflineJsonOption = new("--json", null, "Print machine-readable JSON");
    private static readonly string[] RawSharedFilterNames = ["--machine", "--client", "--cwd", "--since", "--until"];

    public static IReadOnlyList<(string Heading, IReadOnlyList<(string Signature, string Summary)> Entries)> RootSections { get; } =
    [
        ("Context", [
            ("page search <query> [--limit]", "Search knowledge pages semantically"),
            ("page list [--limit] [--verbose]", "List knowledge pages"),
            ("page show <slug>", "Print a knowledge page"),
            ("ws list", "List workstreams by status"),
            ("ws show <name>", "Print a workstream handoff"),
            ("ws new <name> --summary <text> [...]", "Create a new workstream"),
            ("ws update <name> [fields...]", "Update an existing workstream"),
            ("persona <domain> [--client]", "Read filtered persona rules"),
        ]),
        ("Transcripts (raw/)", [
            ("raw search <query> [filters...]", "Semantic recall + gating"),
            ("raw find <query> [filters...] [--any]", "Cross-session FTS5 lookup"),
            ("raw list [filters...] [--month]", "List recent sessions"),
            ("raw outline <id> [--full]", "Turn-by-turn session map"),
            ("raw locate <id> <query> [--any] [--sort]", "In-session FTS5 lookup"),
            ("raw show <id>[#Lfrom-to] [--around] [...]", "Print transcript dialogue"),
            ("raw scan [--client] [--force] [...]", "Scan and capture sessions"),
            ("raw clear [<id>|--client] --yes", "Clear local transcripts"),
        ]),
        ("Service & Setup", [
            ("serve [--managed] [--home <path>]", "Run HTTP API, watcher, sync and capture"),
            ("tray [--no-autostart]", "Launch the system tray companion (offline)"),
            ("service install [--no-start] [--tray]", "Register user background service (offline)"),
            ("service uninstall", "Remove user background service (offline)"),
            ("service start", "Start installed background service (offline)"),
            ("service stop", "Stop installed background service (offline)"),
            ("service restart", "Restart background service process (offline)"),
            ("service status", "Show OS service and port ownership (offline)"),
            ("status", "Show health, repos, models and clients"),
            ("restart", "Reload config.yaml in running service"),
            ("sync [--repo]", "Pull and push git repositories now"),
            ("reindex", "Rebuild the local SQLite search index"),
            ("init [...]", "Initialize config and git repos (offline)"),
            ("check [--context]", "Validate context repo and config (offline)"),
            ("probe [embedding|decision]", "Test configured models (offline)"),
        ]),
        ("Docs & Help", [
            ("docs how-to-use", "System overview & daily usage guide (offline)"),
            ("docs how-to-search", "Agent search & reading reference (offline)"),
            ("docs how-to-write", "Agent writing & validation reference (offline)"),
            ("help [command...]", "Show help for a command or group (offline)"),
        ]),
    ];

    public static IReadOnlyDictionary<string, HelpGroup> Groups { get; } = new HelpGroup[]
    {
        new(
            "page",
            "Search, list and show knowledge pages in context/pages/.",
            ["search", "list", "show"]),
        new(
            "ws",
            "List, inspect, create and update workstream handoffs in context/workstreams/.",
            ["list", "show", "new", "update"]),
        new(
            "raw",
            "Search, find, list, outline, locate, read, scan and clear captured transcripts in raw/.",
            ["search", "find", "list", "outline", "locate", "show", "scan", "clear"],
            SharedFilterNames: RawSharedFilterNames,
            SharedFilterSubcommands: ["search", "find", "list"],
            SharedFilterNote: "Shared filters (search, find, list): --machine <name>  --client <name>  --cwd <text>  --since <time>  --until <time>"),
        new(
            "service",
            "Install, control and inspect the user-level OS background service for `tacit serve`.",
            ["install", "uninstall", "start", "stop", "restart", "status"]),
        new(
            "docs",
            "Print built-in offline reference docs for TacitContext (no query arguments; use 'page search' or 'raw search' to search context).",
            ["how-to-use", "how-to-search", "how-to-write"]),
    }.ToDictionary(group => group.Name, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyDictionary<string, HelpCommand> Commands { get; } = new HelpCommand[]
    {
        new(
            "page list",
            "List knowledge pages",
            "List pages ordered by updated date descending (undated pages last, ties by slug), showing relative path, updated date and title.",
            "tacit page list [options]",
            [],
            [
                new("--limit", "<n>", "Maximum number of pages to list"),
                new("--verbose", null, "Also show line count and summary"),
                JsonOption,
            ],
            [
                "tacit page list",
                "tacit page list --limit 20",
                "tacit page list --verbose",
            ]),

        new(
            "page show",
            "Print a knowledge page",
            "Print a knowledge page for reading.",
            "tacit page show <slug> [options]",
            [new("<slug>", "Page slug or pages/<slug>.md path")],
            [JsonOption],
            [
                "tacit page show my-app",
                "tacit page show pages/my-app.md",
            ],
            RequiresArguments: true),

        new(
            "page search",
            "Search knowledge pages",
            "Search knowledge pages through the running service and print compact cards with relative path, line range, summary, matched excerpt and outgoing links.",
            "tacit page search <query> [options]",
            [new("<query>", "Search query text")],
            [
                new("--limit", "<n>", "Maximum number of results to return"),
                JsonOption,
            ],
            [
                "tacit page search \"connection pool timeout\"",
                "tacit page search \"postgres\" --limit 10",
            ],
            Notes:
            [
                "Write a specific question or phrase with key identifiers; single broad words tend to abstain.",
                "Boolean operators (AND, OR, NOT) and quoted phrases are not supported; query terms are tokenized and matched automatically.",
            ],
            RequiresArguments: true),

        new(
            "ws list",
            "List workstreams",
            "List all workstreams grouped by status (active, paused, done) with their one-line summary.",
            "tacit ws list [options]",
            [],
            [JsonOption],
            ["tacit ws list"]),

        new(
            "ws show",
            "Print a workstream handoff",
            "Print a workstream handoff for continuing the work, followed by the pages it references and their summaries.",
            "tacit ws show <name> [options]",
            [new("<name>", "Workstream slug")],
            [JsonOption],
            ["tacit ws show my-app"],
            RequiresArguments: true),

        new(
            "ws new",
            "Create a new workstream",
            "Create a new active workstream from the default four-section template (Background, Conventions, State, Log).",
            "tacit ws new <name> --summary <text> [options]",
            [new("<name>", "New workstream slug: lowercase letters, digits and hyphens")],
            [
                new("--summary", "<text>", "One-line summary shown in the managed block and list", Required: true),
                new("--background", "<text>", "Initial text for the Background section"),
                new("--conventions", "<text>", "Initial text for the Conventions section"),
                new("--state", "<text>", "Initial text for the State section"),
                JsonOption,
            ],
            [
                "tacit ws new my-app --summary \"Migrate the batch runner.\" --background \"Replacing host crontab.\" --state \"Core scheduler ready.\"",
            ],
            RequiresArguments: true),

        new(
            "ws update",
            "Update an existing workstream",
            "Update one or more fields of an existing workstream in a single commit. --background, --conventions and --state replace their sections; --log appends a dated, machine-signed line (latest 4 kept).",
            "tacit ws update <name> [options]",
            [new("<name>", "Workstream slug")],
            [
                new("--status", "<status>", "New status: active | paused | done"),
                new("--summary", "<text>", "Replace the one-line summary"),
                new("--background", "<text>", "Replace the Background section"),
                new("--conventions", "<text>", "Replace the Conventions section"),
                new("--state", "<text>", "Replace the State section"),
                new("--log", "<text>", "Append a dated line to the Log section (latest 4 kept)"),
                JsonOption,
            ],
            [
                "tacit ws update my-app --state \"API ready; UI tests pending.\" --log \"Finished migration dry-run.\"",
                "tacit ws update my-app --status paused --summary \"Waiting for upstream release.\"",
            ],
            RequiresArguments: true),

        new(
            "persona",
            "Read rules for a persona domain",
            "Print a domain's rules for this machine. Without --client, client-scoped rules keep their prefix; with --client, only rules matching this machine and client are printed with all prefixes stripped.",
            "tacit persona <domain> [options]",
            [new("<domain>", "Domain slug")],
            [
                new("--client", "<name>", "Filter rules for this client as well"),
                JsonOption,
            ],
            [
                "tacit persona release-notes",
                "tacit persona release-notes --client claude",
            ],
            RequiresArguments: true),

        new(
            "raw search",
            "Search captured transcripts semantically",
            "Search captured transcripts in raw/ with hybrid recall, decision gating and optional SQL metadata pre-filters.",
            "tacit raw search <query> [options]",
            [new("<query>", "Search question or descriptive phrase")],
            [
                new("--machine", "<name>", "Filter by machine name"),
                new("--client", "<name>", "Filter by client name"),
                new("--cwd", "<text>", "Filter by working directory substring (case-insensitive)"),
                new("--since", "<time>", "Only sessions active since YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--until", "<time>", "Only sessions active up to YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--limit", "<n>", "Maximum number of results to return"),
                JsonOption,
            ],
            [
                "tacit raw search \"why did sqlite lock fail\" --cwd my-app --since 7d",
            ],
            Notes:
            [
                "Queries span all machines and clients by default; write a specific question or phrase (single broad words tend to abstain).",
                "Boolean operators (AND, OR, NOT) and quoted phrases are not supported; for exact keyword or prefix lookup, use `tacit raw find`.",
            ],
            RequiresArguments: true),

        new(
            "raw find",
            "Cross-session FTS5 lookup",
            "Find captured transcripts across sessions in raw/ using FTS5. Space-separated terms must all appear in the same chunk (including session title, project and bounded tool summaries) unless --any is set; matching sessions are sorted newest first by default.",
            "tacit raw find <query> [options]",
            [new("<query>", "Space-separated keywords, prefix* wildcards or double-quoted phrases")],
            [
                new("--machine", "<name>", "Filter by machine name"),
                new("--client", "<name>", "Filter by client name"),
                new("--cwd", "<text>", "Filter by working directory substring (case-insensitive)"),
                new("--since", "<time>", "Only sessions active since YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--until", "<time>", "Only sessions active up to YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--limit", "<n>", "Maximum number of results to return", Default: "10"),
                new("--any", null, "Match chunks containing any term (OR) instead of all terms (AND)"),
                new("--sort", "<mode>", "Sort matching sessions: recent or relevance", Default: "recent"),
                JsonOption,
            ],
            [
                "tacit raw find \"systemd oom\" --since 14d",
                "tacit raw find \"migrat*\" --cwd my-app",
                "tacit raw find '\"connection refused\" port' --any --sort relevance --limit 20",
            ],
            Notes:
            [
                "Unquoted ASCII alphanumeric tokens of length >= 2 ending in * match prefixes (e.g. migrat*); regex and boolean operators (AND, OR, NOT) are not supported.",
                "When a card shows `+N more in session`, run `tacit raw locate <id> \"<query>\"` to list every matching chunk inside that session.",
                "When a match hits a tool summary, cards show `Tool: ...` inline. Run `tacit raw show <id>#L<from>-<to> --tools` to inspect full tool runs.",
            ],
            RequiresArguments: true),

        new(
            "raw list",
            "List recent captured transcripts",
            "List captured sessions newest active first (up to 20 by default), showing id, local active time, line count, project and title. Titles reflect the session opening and topics may drift; use `tacit raw search` or `tacit raw find` to look up content.",
            "tacit raw list [options]",
            [],
            [
                new("--machine", "<name>", "Filter by machine name"),
                new("--client", "<name>", "Filter by client name"),
                new("--month", "<YYYY-MM>", "Filter by active month"),
                new("--cwd", "<text>", "Filter by working directory substring (case-insensitive)"),
                new("--since", "<time>", "Only sessions active since YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--until", "<time>", "Only sessions active up to YYYY-MM-DD or <n>h/<n>d/<n>w"),
                new("--limit", "<n>", "Maximum number of sessions to list", Default: "20"),
                JsonOption,
            ],
            [
                "tacit raw list --cwd my-app --since 14d",
                "tacit raw list --since 2026-12-01 --until 2026-12-07 --limit 50",
                "tacit raw list --machine workstation --client claude --month 2026-12",
            ]),

        new(
            "raw outline",
            "Print a turn-by-turn session outline",
            "Print a deterministic turn-by-turn map of a captured transcript (`T1..Tn` with 1-based line ranges). Sessions over 40 turns show the first 10 and last 20 turns by default unless --full is passed.",
            "tacit raw outline <id> [options]",
            [new("<id>", "Transcript short id (raw:<hash8>) or full canonical id (no #L range)")],
            [
                new("--full", null, "Show all turns without truncating the middle"),
                JsonOption,
            ],
            [
                "tacit raw outline raw:a3f9c20b",
                "tacit raw outline raw:a3f9c20b --full",
            ],
            Notes:
            [
                "Read any turn range from the outline with `tacit raw show <id>#L<from>-<to>` (add `--around 1` for neighboring turns).",
            ],
            RequiresArguments: true),

        new(
            "raw locate",
            "In-session FTS5 chunk lookup",
            "Find all matching chunks inside one captured transcript using FTS5 without deduplication. Sorted in line order by default, or by BM25 with --sort relevance.",
            "tacit raw locate <id> <query> [options]",
            [
                new("<id>", "Transcript short id (raw:<hash8>) or full canonical id (no #L range)"),
                new("<query>", "Space-separated keywords, prefix* wildcards or double-quoted phrases"),
            ],
            [
                new("--limit", "<n>", "Maximum number of chunks to return", Default: "10"),
                new("--any", null, "Match chunks containing any term (OR) instead of all terms (AND)"),
                new("--sort", "<mode>", "Sort matching chunks: lines or relevance", Default: "lines"),
                JsonOption,
            ],
            [
                "tacit raw locate raw:a3f9c20b \"busy_timeout\"",
                "tacit raw locate raw:a3f9c20b \"migrat* lock\" --any --sort relevance --limit 20",
            ],
            Notes:
            [
                "Unquoted ASCII alphanumeric tokens of length >= 2 ending in * match prefixes (e.g. migrat*); regex and boolean operators (AND, OR, NOT) are not supported.",
                "Cards preserve full `raw:<hash8>#L<from>-<to>` handles so you can pass them directly to `tacit raw show`.",
            ],
            RequiresArguments: true),

        new(
            "raw show",
            "Print transcript dialogue",
            "Print a captured session as readable dialogue with folded tool previews and a default 12,000-character budget. Append #L<from>-<to> to read an exact range, or add --around <n> to expand by logical turns.",
            "tacit raw show <id> [options]",
            [new("<id>", "Transcript short id (raw:<hash8>) or full canonical id (raw:machine/client/YYYY-MM/session), optional #Lfrom-to")],
            [
                new("--from", "<line>", "First line to read (1-based)"),
                new("--to", "<line>", "Last line to read, inclusive (1-based)"),
                new("--limit", "<n>", "Maximum number of lines to read"),
                new("--tail", "<n>", "Read the last N lines of the session"),
                new("--around", "<n>", "Expand the target line range by N logical turns before and after"),
                new("--tools", null, "Expand tool summary lines instead of folding consecutive tools"),
                new("--full", null, "Disable character budget and per-message truncation"),
                JsonOption,
            ],
            [
                "tacit raw show raw:a3f9c20b#L40-52 --around 1",
                "tacit raw show workstation/claude/2026-12/s1 --tail 30 --tools",
                "tacit raw show raw:a3f9c20b#L42 --full",
            ],
            Notes:
            [
                "Use `tacit raw outline <id>` to browse a long session's turn map before reading ranges.",
                "Messages over 3,500 characters are head/tail trimmed by default unless --full or an exact single line (#L42) is requested.",
            ],
            RequiresArguments: true),

        new(
            "raw scan",
            "Scan and capture sessions now",
            "Invoke configured client capture plugins and write normalized sessions into raw/. Exits 1 if any client plugin fails.",
            "tacit raw scan [options]",
            [],
            [
                new("--client", "<name>", "Scan only this configured client"),
                new("--force", null, "Capture active sessions immediately without waiting for the idle window"),
                new("--rescan", null, "Ignore saved cursors and re-parse all source sessions without deleting old archives"),
                new("--dry-run", null, "Report what would be captured without writing"),
                JsonOption,
            ],
            [
                "tacit raw scan --client claude --dry-run --rescan",
                "tacit raw scan --force",
            ]),

        new(
            "raw clear",
            "Clear captured transcripts on this machine",
            "Delete captured transcripts belonging strictly to this machine (one session by id, one client, or all of this machine's archives), commit deletions to git, and update state/capture.db and the search index.",
            "tacit raw clear [<id>] [options]",
            [new("[<id>]", "Optional single transcript id to clear (mutually exclusive with --client)")],
            [
                new("--client", "<name>", "Clear all transcripts and watermarks for this client on this machine"),
                new("--yes", null, "Confirm destructive deletion on this machine", Required: true),
                JsonOption,
            ],
            [
                "tacit raw clear raw:workstation/claude/2026-12/s1 --yes",
                "tacit raw clear --client claude --yes",
                "tacit raw clear --yes",
            ]),

        new(
            "serve",
            "Run the background service",
            "Run the HTTP API, web UI, file watcher, managed block injector, git sync and transcript capture until Ctrl+C or a loopback shutdown request.",
            "tacit serve [options]",
            [],
            [
                new("--managed", null, "Mark this process as managed by the OS service manager (also hides a standalone Windows console)"),
                new("--home", "<path>", "Override TACIT_HOME for this process"),
            ],
            [
                "tacit serve",
                "tacit serve --managed",
            ]),

        new(
            "tray",
            "Launch the system tray companion",
            "Start the companion `tacit-tray` executable beside `tacit` in the background and return immediately. Exits 1 when `tacit-tray` is not present.",
            "tacit tray [options]",
            [],
            [
                new("--no-autostart", null, "Launch the tray without starting the background service if it is stopped"),
            ],
            [
                "tacit tray",
                "tacit tray --no-autostart",
            ]),

        new(
            "service install",
            "Register the user background service or tray autostart",
            "Register a user-level background service (macOS LaunchAgent, Linux systemd --user, Windows Task Scheduler) and start it immediately unless --no-start is set. Pass --tray to register only the system tray companion for login autostart (and ~/Applications/TacitContext.app on macOS) without installing an OS background service. Automatically initializes TACIT_HOME when config.yaml is missing. Idempotent: re-running refreshes the executable path and config.",
            "tacit service install [options]",
            [],
            [
                new("--no-start", null, "Write and register the configuration without starting it"),
                new("--tray", null, "Register only the system tray companion for login autostart (no OS background service)"),
                OfflineJsonOption,
            ],
            [
                "tacit service install",
                "tacit service install --tray",
                "tacit service install --no-start",
                "tacit service install --json",
            ]),

        new(
            "service uninstall",
            "Stop and remove the user background service and tray autostart",
            "Stop the managed background service if running and remove both the OS service registration and tray autostart entry. Idempotent when already uninstalled.",
            "tacit service uninstall [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit service uninstall",
                "tacit service uninstall --json",
            ]),

        new(
            "service start",
            "Start the installed background service",
            "Start an already-installed user background service. Idempotent when the managed service is already running.",
            "tacit service start [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit service start",
                "tacit service start --json",
            ]),

        new(
            "service stop",
            "Stop the managed background service",
            "Stop the managed background service. Refuses to stop an external foreground `tacit serve` process or another TACIT_HOME instance.",
            "tacit service stop [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit service stop",
                "tacit service stop --json",
            ]),

        new(
            "service restart",
            "Restart the background service process",
            "Perform a full OS-level process restart of the installed background service (required after changing server.port or upgrading binaries).",
            "tacit service restart [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit service restart",
                "tacit service restart --json",
            ]),

        new(
            "service status",
            "Show OS service registration and port ownership",
            "Report whether the OS background service is installed and whether the configured port is managed, external, in conflict or stopped.",
            "tacit service status [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit service status",
                "tacit service status --json",
            ]),

        new(
            "status",
            "Show service health and state",
            "Show version, config/log paths, repositories, configured models, context counts, index coverage and clients.",
            "tacit status [options]",
            [],
            [JsonOption],
            [
                "tacit status",
                "tacit status --json",
            ]),

        new(
            "restart",
            "Reload config.yaml in the running service",
            "Ask the running service to reload config.yaml in place and wait until the reload applies or rolls back. Changing server.port requires restarting `tacit serve`.",
            "tacit restart [options]",
            [],
            [OfflineJsonOption],
            [
                "tacit restart",
                "tacit restart --json",
            ]),

        new(
            "sync",
            "Sync git repositories now",
            "Pull then push context/ and/or raw/. Exits 1 when a repository stays offline or paused on a conflict.",
            "tacit sync [options]",
            [],
            [
                new("--repo", "<repo>", "Repository to sync: context | raw | all", Default: "all"),
                JsonOption,
            ],
            [
                "tacit sync",
                "tacit sync --repo context",
            ]),

        new(
            "init",
            "Initialize ~/.tacit repositories",
            "Create config.yaml (only non-default entries) and initialize or clone the context/ and raw/ git repositories. Runs offline.",
            "tacit init [options]",
            [],
            [
                new("--context", "<path>", "Context repository folder", Default: "~/.tacit/context"),
                new("--raw", "<path>", "Transcript repository folder", Default: "~/.tacit/raw"),
                new("--context-remote", "<url>", "Git remote URL to clone or set as origin for context/"),
                new("--raw-remote", "<url>", "Git remote URL to clone or set as origin for raw/"),
            ],
            [
                "tacit init",
                "tacit init --context-remote git@example.com:user/context.git",
            ]),

        new(
            "check",
            "Validate context repository and config offline",
            "Check a context repository (and config.yaml when no --context path is passed) without running `tacit serve`.",
            "tacit check [options]",
            [],
            [
                new("--context", "<path>", "Context repository folder to validate (default: context.path in config.yaml)"),
                OfflineJsonOption,
            ],
            [
                "tacit check",
                "tacit check --context /path/to/context",
                "tacit check --json",
            ]),

        new(
            "probe",
            "Test configured models offline",
            "Send one fixed request to each configured model in config.yaml and report latency. Runs offline; exits 1 when a model is not configured or fails.",
            "tacit probe [embedding|decision] [options]",
            [new("[role]", "Optional model role to probe: embedding | decision")],
            [OfflineJsonOption],
            [
                "tacit probe",
                "tacit probe embedding",
                "tacit probe --json",
            ]),

        new(
            "reindex",
            "Rebuild the local search index",
            "Drop and rebuild cache/index.db from context/ and raw/; vectors follow in the background.",
            "tacit reindex [options]",
            [],
            [JsonOption],
            [
                "tacit reindex",
                "tacit reindex --json",
            ]),

        new(
            "docs how-to-use",
            "Print the offline system overview and usage guide",
            "Print the offline guide covering TacitContext capabilities, the four context layers, daily workflows, persona hygiene and permission boundaries.",
            "tacit docs how-to-use",
            [],
            [],
            ["tacit docs how-to-use"]),

        new(
            "docs how-to-search",
            "Print the offline agent search reference",
            "Print the concise offline reference for searching, filtering and inspecting pages and transcripts.",
            "tacit docs how-to-search",
            [],
            [],
            ["tacit docs how-to-search"]),

        new(
            "docs how-to-write",
            "Print the offline agent write reference",
            "Print the concise offline reference for creating, updating and validating workstreams, pages and persona.",
            "tacit docs how-to-write",
            [],
            [],
            ["tacit docs how-to-write"]),

        new(
            "help",
            "Show help for a command or group",
            "Show root help, group subcommands with options, or detailed help for any command. Runs offline.",
            "tacit help [command...]",
            [new("[command...]", "Optional group or command name (e.g. raw, raw show)")],
            [],
            [
                "tacit help",
                "tacit help raw",
                "tacit help raw show",
            ]),
    }.ToDictionary(command => command.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every valid first command word paired with its valid second words.</summary>
    public static IReadOnlyDictionary<string, string[]> Words { get; } = BuildWords();

    public static string RenderRoot(TerminalStyle style)
    {
        var text = new StringBuilder();
        text.Append(style.Bold($"TacitContext {ProductVersion.Current}"));
        text.Append(style.Dim(" — Cross-client local personal context")).Append('\n');
        text.Append('\n');
        text.Append(style.Heading("Usage:")).Append(" tacit <command> [options]\n");

        foreach (var (heading, entries) in RootSections)
        {
            text.Append('\n').Append(style.Heading(heading + ":")).Append('\n');
            var rows = entries
                .Select(entry => (entry.Signature, style.Accent(entry.Signature), entry.Summary, (string?)null, (string?)null))
                .ToList();
            style.AppendRows(text, rows, minLeftWidth: 28, maxLeftWidth: 42);
        }

        text.Append('\n').Append(style.Heading("Global Options:")).Append('\n');
        style.AppendRows(text,
        [
            ("-h, --help", style.Accent("-h, --help"), "Show help", (string?)null, (string?)null),
            ("-v, --version", style.Accent("-v, --version"), "Show version", (string?)null, (string?)null),
        ], minLeftWidth: 14, maxLeftWidth: 16);

        text.Append('\n');
        text.Append(style.Dim("Raw filters (search/find/list): --machine, --client, --cwd, --since, --until, --limit.")).Append('\n');
        text.Append(style.Dim("Most query, write and diagnostic commands support --json. Run 'tacit <cmd> --help' for examples and notes.")).Append('\n');
        text.Append(style.Dim("Exit codes: 0 success, 1 failed or refused, 2 usage error.")).Append('\n');
        return text.ToString();
    }

    public static string RenderGroup(HelpGroup group, TerminalStyle style)
    {
        var text = new StringBuilder();
        style.AppendWrapped(text, group.Description);
        text.Append('\n');
        text.Append(style.Heading("Usage:")).Append('\n');
        text.Append("  ").Append(style.Accent($"tacit {group.Name} <subcommand> [options]")).Append('\n');

        if (group.SharedFilterNote is { Length: > 0 } sharedNote)
            text.Append('\n').Append(style.Dim(sharedNote)).Append('\n');

        text.Append('\n').Append(style.Heading("Subcommands:")).Append('\n');
        var sharedSet = group.SharedFilterNames is { Count: > 0 } names
            ? new HashSet<string>(names, StringComparer.OrdinalIgnoreCase)
            : null;
        var sharedSubs = group.SharedFilterSubcommands is { Count: > 0 } subs
            ? new HashSet<string>(subs, StringComparer.OrdinalIgnoreCase)
            : null;

        for (var i = 0; i < group.Subcommands.Count; i++)
        {
            if (i > 0)
                text.Append('\n');
            var sub = group.Subcommands[i];
            var command = Commands[$"{group.Name} {sub}"];
            text.Append("  ").Append(style.Accent(command.Usage)).Append("  ").Append(style.Dim(command.Summary)).Append('\n');
            var stripShared = sharedSet is not null && (sharedSubs is null || sharedSubs.Contains(sub));
            var options = stripShared
                ? command.Options.Where(option => !sharedSet!.Contains(option.Name)).ToList()
                : command.Options;
            if (options.Count > 0)
            {
                var line = string.Join("  ", options.Select(FormatCompactOption));
                style.AppendWrapped(text, line, indent: 4);
            }
        }

        text.Append('\n');
        text.Append(style.Dim($"Run 'tacit {group.Name} <subcommand> --help' for full details, notes and examples.")).Append('\n');
        return text.ToString();
    }

    public static string RenderGroupSummary(HelpGroup group, TerminalStyle style)
    {
        var text = new StringBuilder();
        text.Append(style.Heading("Subcommands:")).Append('\n');
        var rows = group.Subcommands.Select(sub =>
        {
            var full = $"{group.Name} {sub}";
            var summary = Commands[full].Summary;
            return (sub, style.Accent(sub), summary, (string?)null, (string?)null);
        }).ToList();
        style.AppendRows(text, rows, minLeftWidth: 14, maxLeftWidth: 18);
        text.Append('\n');
        text.Append(style.Dim($"Run 'tacit {group.Name} --help' for options.")).Append('\n');
        return text.ToString();
    }

    public static string RenderCommand(HelpCommand command, TerminalStyle style)
    {
        var text = new StringBuilder();
        style.AppendWrapped(text, command.Description);
        text.Append('\n');
        AppendUsageSections(text, command, style);

        if (command.Notes is { Count: > 0 })
        {
            text.Append('\n').Append(style.Heading("Notes:")).Append('\n');
            foreach (var note in command.Notes)
                style.AppendWrapped(text, note, indent: 2);
        }

        if (command.Examples.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Examples:")).Append('\n');
            foreach (var example in command.Examples)
                text.Append("  ").Append(style.Dim(example)).Append('\n');
        }

        return text.ToString();
    }

    public static string RenderUsage(HelpCommand command, TerminalStyle style)
    {
        var text = new StringBuilder();
        AppendUsageSections(text, command, style);
        text.Append('\n');
        text.Append(style.Dim($"Run 'tacit {command.Name} --help' for details.")).Append('\n');
        return text.ToString();
    }

    private static string FormatCompactOption(HelpOption option)
    {
        var name = option.Placeholder is null ? option.Name : $"{option.Name} {option.Placeholder}";
        if (option.Required)
            return $"{name} (required)";
        return option.Default is not null ? $"{name} [default: {option.Default}]" : name;
    }

    private static void AppendUsageSections(StringBuilder text, HelpCommand command, TerminalStyle style)
    {
        text.Append(style.Heading("Usage:")).Append('\n');
        text.Append("  ").Append(style.Accent(command.Usage)).Append('\n');

        if (command.Arguments.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Arguments:")).Append('\n');
            var rows = command.Arguments
                .Select(arg => (arg.Name, style.Accent(arg.Name), arg.Description, (string?)null, (string?)null))
                .ToList();
            style.AppendRows(text, rows, minLeftWidth: 16, maxLeftWidth: 24);
        }

        if (command.Options.Count > 0)
        {
            text.Append('\n').Append(style.Heading("Options:")).Append('\n');
            AppendOptions(text, command.Options, style);
        }
    }

    private static void AppendOptions(StringBuilder text, IReadOnlyList<HelpOption> options, TerminalStyle style)
    {
        var rows = options.Select(option =>
        {
            var plainLeft = option.Placeholder is null ? option.Name : $"{option.Name} {option.Placeholder}";
            var styledLeft = option.Placeholder is null
                ? style.Accent(option.Name)
                : $"{style.Accent(option.Name)} {style.Dim(option.Placeholder)}";
            var plainSuffix = option.Required
                ? "(required)"
                : option.Default is not null
                    ? $"[default: {option.Default}]"
                    : null;
            var styledSuffix = option.Required
                ? style.Yellow("(required)")
                : option.Default is not null
                    ? style.Dim($"[default: {option.Default}]")
                    : null;
            return (plainLeft, styledLeft, option.Description, plainSuffix, styledSuffix);
        }).ToList();
        style.AppendRows(text, rows, minLeftWidth: 18, maxLeftWidth: 26);
    }

    private static Dictionary<string, string[]> BuildWords()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Commands.Keys)
        {
            var parts = key.Split(' ', 2);
            if (!map.TryGetValue(parts[0], out var subs))
            {
                subs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                map[parts[0]] = subs;
            }
            if (parts.Length == 2)
                subs.Add(parts[1]);
        }
        return map.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
    }
}
