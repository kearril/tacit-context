# Changelog

**English** · [简体中文](CHANGELOG.zh-CN.md)

All notable user-visible changes are recorded here starting from `1.0.0`. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

Each release uses a `## <version> - <date>` heading; upcoming changes live under `## Unreleased`. Major and minor releases open with a one-sentence summary, breaking changes or required migration steps sit in a top `> [!IMPORTANT]` callout, and entries are grouped under `Added`, `Changed`, `Deprecated`, `Removed`, `Fixed`, and `Security`.

## Unreleased

### Added
- **Lightweight cross-platform system tray companion (`tacit-tray`)**: ships a native Rust system tray companion alongside `tacit` on macOS, Windows, and Linux (using pure-Rust `ksni` on Linux with zero GTK dependencies) with hybrid-attach ownership detection (`Service` / `Tray` / `External` / `Stopped` / `Conflict`), one-click Web Console / folder / log shortcuts, background update-check polling, `tacit tray [--no-autostart]`, and `tacit service install --tray` login autostart (including a local unquarantined `~/Applications/TacitContext.app` launcher on macOS).
- **User-level background service management (`tacit service`)**: adds `tacit service install [--no-start] [--tray]`, `uninstall`, `start`, `stop`, `restart`, and `status` across macOS (`LaunchAgent`), Linux (`systemd --user`), and Windows (non-admin Task Scheduler) with stable Homebrew/Scoop path normalization, plus loopback-only graceful shutdown (`POST /api/shutdown`) and process ownership metadata (`pid`, `managed`) on `GET /api/status`.
- **Progressive long-session reading (`tacit raw outline` and `tacit raw show --around` / `--full`)**: adds standalone `tacit raw outline <id> [--full]` for deterministic turn-by-turn session maps, plus logical-turn expansion around target lines, a 12,000-character output budget with head/tail folding for oversized entries, and folded tool-call previews inline in `tacit raw show` while keeping `GET /api/raw/lines` lossless JSONL.
- **In-session chunk lookup and enriched `tacit raw find` results (`tacit raw locate` and `tacit raw find`)**: adds standalone `tacit raw locate <id> <query>` (`POST /api/raw/locate`, `--sort lines|relevance`) to list every matching chunk within one transcript without session deduplication; `tacit raw find` supports unquoted ASCII trailing prefix wildcards (`prefix*`), `+N more in session` (`sessionHits`) counts on cross-session hits, and inline `Tool:` lines (`matchedTool`) when matches land in tool summaries.
- **Deterministic 8-character hex short handles (`raw:<hash8>`)**: displays compact 8-character hex handles (extending automatically on collision) across raw search and listing output while accepting both 6+ character hex prefixes and full canonical paths across `raw outline`, `raw locate`, `raw show`, `raw clear`, and corresponding HTTP routes, returning `409 Conflict` with candidates when a prefix is ambiguous.
- **Built-in usage guide (`tacit docs how-to-use`)**: adds an offline guide for explaining TacitContext concepts and daily workflow to new users, and updates managed blocks to point agents to it when users ask how to use the system.
- **Confidence percentages and secondary anchors on `tacit raw search`**: surfaces integer confidence percentages at the front of each card and appends `Also: #Lfrom-to` (`secondaryRange` in JSON) when a second chunk from the same session also scores strongly.
- **Interactive terminal formatting and progress indicators**: renders semantic status icons, a vector-embedding progress bar in `tacit status`, CJK-aware borderless tables with headers (including `tacit raw list`), light coloring on search results and `tacit raw show`, and `stderr` progress spinners on slow commands when running in an interactive terminal, while keeping piped, `TERM=dumb`, and `--json` output compact plain text.
- **Per-client capture run observability (`tacit status` & Web UI)**: tracks each capture-enabled client's last run time, last successful scan time, last new/updated transcript time, and redacted last error across restarts and reindexing, surfacing failures in `tacit status`, the Overview device status notices, and connected client cards with direct links to service logs.

### Changed
- **Graceful model-free and single-model fallback on `page search` and `raw search`**: returns lexical or unreranked results instead of `503` when embedding or decision models are unconfigured, distinguishing `not configured` from `unavailable` in `notes`.
- **Web Overview redesigned as a single-screen dashboard**: replaces the 3D starfield with a half-year activity heatmap, a device status card with vector coverage ring, full-color connected client cards, cumulative memory trends, and session breakdowns, moving sync, scan, reindex, and restart shortcuts into the device status card and removing the top-bar status pill.
- **Streamlined Overview device status card and top-bar version update pill**: removes the redundant sync/model rows and card version line in favor of four quick-action icon buttons, a three-column runtime summary, a clickable tip strip, and a full-height vector coverage ring; moves the version into an independent top-bar pill that checks for updates on click.
- **Faster Web Overview switching and leaner initial load**: consolidates heatmap tooltips into one delegated instance, skips cached KPI and chart replay animations when returning to Overview, lazy-loads routes, and keeps charts and Markdown dependencies out of initial `modulepreload` tags.
- **Interactive Overview breakdown matrix and rounded quick-action buttons**: replaces the session breakdown donut with a segmented proportion bar and interactive ranking list, and shapes the four device status quick-action buttons as circular glass icons.
- **Web Settings redesigned with grouped sidebar and info tooltips**: consolidates the two-column card grid into a grouped navigation sidebar with a single content sheet, hash deep-linking, and a floating save bar, moving secondary guidance into lightweight hover tooltips.
- **Web palette switched to Nord (Snow Storm / Polar Night)**: migrates light and dark tokens, the unified Frost heatmap scale, chart series, and syntax highlighting colors to Nord with WCAG-checked contrast and aligned logo drop-shadow hue.
- **Lightweight mobile and narrow-viewport support in the Web UI**: docks the primary navigation pill at the bottom with safe-area padding and toast clearance on phones, switches `Pages`, `Persona`, `Workstreams`, and `Raw` to single-pane list/detail navigation with a back bar, makes the Overview heatmap horizontally scrollable anchored to the latest week, and prevents clipping on detail headers, popovers, related pills, and the Settings floating save bar.
- **Localized, streamlined tray menu with native update alerts**: `tacit-tray` automatically switches between Chinese and English based on the OS locale, condenses the status row to state and version while keeping port and ownership details in the hover tooltip, merges Start/Stop into a single dynamic item, and reports manual update checks through native dialogs or notifications.
- **Upgraded Web context reading and navigation**: adds on-demand code syntax highlighting, KaTeX math rendering, external link indicators, and a floating right-edge outline and full-session Raw prompt jump rail, along with collapsible Pages relation popovers, collapsible long Raw prompts, and a compact reversible Workstreams log column.
- **Unified Web UI control geometry and surface craft**: standardizes border radii, surface contrast, focus rings, and transitions across buttons, inputs, selects, popovers, and dialogs in both light and dark themes.
- **Raw capture redaction now uses an embedded Gitleaks rule set**: the host loads the Gitleaks default rules plus local supplements through Picket before writing to `raw/`, covering Context7 `ctx7sk-`, authorization headers, URL credentials, and short assignments; decoded matches mask their whole line, and a redaction failure skips that client's run without advancing its cursors.
- **Two-level `help` layout and `tacit docs how-to-*` command rename**: `tacit --help` now prints a flat overview of all commands and core signatures, group help (`tacit <group> --help`) displays subcommand options directly while group errors stay concise, and built-in offline docs move under `tacit docs how-to-use` / `how-to-search` / `how-to-write` (removing `tacit guide`).
- **Derived index upgraded to Schema v2 (automatic lossless rebuild)**: chunks transcripts along logical turns with local question anchors, separates `pages_fts` and weighted three-column `raw_fts`, persists chunk-level timestamps, and raises per-chunk tool indexing to 1,500 characters; upgrades rebuild `cache/index.db` automatically without touching `state/capture.db` cursors.
- **Controlled multi-chunk decision pooling and same-session probability merging for `raw search`**: applies per-session channel caps with steeper RRF fusion, feeds a 24-slot decision pool (16 distinct sessions reserved plus non-overlapping second chunks) enriched with chunk dates and compact tool digests, and sums same-session Softmax probabilities to improve long-session chunk accuracy and multi-session recall.

### Removed
- **Secret detection on the `context/` side**: removes the workstream write-time credential block and `tacit check` secret scan, and deletes `--confirm-no-secret` along with the `confirmNoSecret` request field (old calls are rejected as unknown options or fields).

### Fixed
- **Shell commands dropped by reference capture plugins**: fixed `claude.py`, `omp.py`, and `antigravity.py` preferring generic descriptions over actual shell command strings when summarizing command tool calls.
- **Cross-day sessions missed by `--until` filters**: aligned `--since`/`--until` filtering across `tacit raw list`, `raw search`, and `raw find` to test session-interval intersection so multi-day transcripts are not excluded by end-date bounds.
- **Horizontal text overflow in Web detail readers**: fixed a grid width constraint in detail panes where wide code blocks or tables expanded the entire reader container and prevented dialogue paragraphs on Raw, Pages, Workstreams, and Persona pages from wrapping within the viewport.
- **Capture plugin `stderr` redaction and Web scan toast feedback**: redacts credentials from plugin `stderr` before writing to service logs or status summaries, and updates the Web quick-scan toast to report both added and updated sessions or surface per-client plugin errors directly.

## 2.4.0 - 2026-12-24

Adds asymmetric embedding query prefixes, tighter `tacit raw list` time bounds and default paging, pagination footers on `tacit raw show`, and clearer offline agent guides.

### Added
- **Asymmetric embedding query prefix (`models.embedding.queryPrefix`)**: configure an optional query-side prefix in `config.yaml` or Web Settings (preserving edge spaces and line breaks) for models such as `Qwen3-Embedding`, `E5-instruct`, or `harrier-oss`; document vectors stay unchanged and require no reindexing.
- **`--until` and total count on `tacit raw list` (`GET /api/raw`)**: bound session listings by end time alongside `--since`, and surface the matching `total` count so truncated CLI output reports `Showing 20 of N sessions`.
- **Pagination footer on truncated `tacit raw show`**: plain-text output appends a one-line hint with remaining line count and ready-to-use `#L` / `--tail` arguments (`--json` is unchanged).
- **Zero-match and model-free lookup hints**: `tacit raw find` adds concise recovery hints in `notes` when nothing matches or no keywords are indexable, and unconfigured-model errors on `page search` / `raw search` suggest `tacit page list --verbose` and `tacit raw find`.

### Changed
- **Default 20-session limit on `tacit raw list`**: prints the 20 most recently active sessions by default unless `--limit` is passed (`GET /api/raw` without `limit` still returns all sessions for the Web UI).
- **Clearer `tacit guide` references and `## Workstreams` scope**: `guide search` puts `tacit raw search` ahead of `tacit raw find`, highlights `tacit page list --verbose`, and notes `raw list` title-drift bounds; `guide write` documents strict YAML frontmatter keys, `persona.md` syntax, direct workstream edits, and online/offline boundaries; managed blocks clarify that `## Workstreams` lists active workstreams.

### Fixed
- **Outdated Windows `tacit.exe` icon**: updated the embedded CLI icon across all resolutions (`16–256 px`) to match the current brand icon.
- **Parameterless commands ignoring extra arguments**: `tacit guide search`, `tacit guide write`, and `tacit serve` now reject unexpected arguments or unknown flags with exit code 2 and empty `stdout`.

## 2.3.2 - 2026-12-24

### Added
- **CLI usage-error self-healing**: unknown top-level commands print the root overview, and invalid arguments or flags on a known command print compact `Usage`, `Arguments`, and `Options` directly on `stderr`.

### Changed
- **Split `tacit guide` into `search` and `write`**: `guide` is now a command group providing two concise offline references; bare `tacit guide` exits with code 2 and lists both subcommands.
- **Leaner client managed blocks**: replaced inline `page`/`raw`/`ws` query hints in `## Context` with on-demand pointers to `tacit guide search` and `tacit guide write`, and shortened the opening marker to `<!-- tacit:begin managed by TacitContext; do not edit here -->`.

## 2.3.1 - 2026-12-23

### Fixed
- **3D overview starfield crash on load**: pinned the 3D graph dependency away from an upstream regression (`e.resetCountdown is not a function`) that crashed the Web UI overview page when rendering nodes.

## 2.3.0 - 2026-12-23

Introduces dedicated zero-model lexical search (`tacit raw find`), strengthens page-to-workstream linking guidance, and fixes long-running subprocess handle leaks.

> [!IMPORTANT]
> **Breaking:** `tacit raw search --fast` and the `fast` field on `POST /api/raw/search` have been removed in favor of `tacit raw find` (`POST /api/raw/find`). Client managed blocks and built-in guidance update automatically with no config changes required.

### Added
- **Dedicated lexical lookup (`tacit raw find` / `POST /api/raw/find`)**: zero-model transcript lookup matching all space-separated terms in one chunk by default (with `"quoted phrases"`, adjacent 3+ char CJK matching, and `--any`), newest-first ordering (`--sort relevance` for BM25), body-over-title selection, and focused overlap excerpts.

### Changed
- **Stronger page-to-workstream linking guidance**: managed blocks and `tacit guide` now prompt agents to link created or updated pages via `[[slug]]` from related pages and persistent workstream sections.

### Removed
- **`tacit raw search --fast` and `POST /api/raw/search` `fast` field**: superseded by `tacit raw find` (`POST /api/raw/find`).

### Fixed
- **Subprocess handle leak in `tacit serve`**: background Git syncs and capture scans now release redirected stream handles immediately on exit, error, timeout, or cancellation, and still honor timeouts when a stalled plugin stops reading large `stdin` payloads.

## 2.2.0 - 2026-12-16

Ships Web UI 2.0 with a 3D overview graph, `tacit page show`, and Capture Plugin Protocol v1.1.

> [!IMPORTANT]
> **Breaking:** `clients[].sessionsDir` has been removed (Capture Plugin Protocol v1.1), along with `/api/activity/*` and legacy `/about` and `/settings/logs` Web routes.
> **Upgrade:** Remove `sessionsDir` entries from `config.yaml` and update locally copied reference plugins (`claude.py`, `omp.py`, `antigravity.py`); unknown config keys fail validation.

### Added
- **Read-only context graph API (`GET /api/graph`)**: returns pages, workstreams, and indexed raw sessions for the overview graph.
- **Web UI 2.0**: rebuilt the light/dark console with a GPU-batched 3D particle starfield overview (motion off by default), redesigned `Persona`/`Workstreams`/`Pages`/`Raw` views, a unified Bento `Settings` page, and refreshed brand and client icons.
- **`tacit page show <slug>`**: prints a page's Markdown body without frontmatter (`--json` returns the full page document).

### Changed
- **Leaner `tacit page list` and `tacit ws show`**: `page list` prints compact `path  date  title` rows by default (`--verbose` restores line counts and summaries); `ws show` strips frontmatter and omits pure-wikilink `## References` sections already expanded below.
- **Updated agent guidance**: managed blocks, `tacit guide`, and `tacit help` now document `tacit page show` and `tacit raw show`.

### Removed
- **`clients[].sessionsDir` (Capture Plugin Protocol v1.1)**: source discovery now belongs to each plugin (`stdin` `version` is `"1.1"`); reference plugins default to standard client folders and accept `--sessions-dir <path>`.
- **`/api/activity/*` and legacy Web routes**: `/api/activity/days` and `/api/activity/{date}` are replaced by `GET /api/graph`; `/about` and `/settings/logs` moved into `/settings`.

### Fixed
- **Settings unsaved-changes guard**: leaving Settings via top navigation now prompts before discarding unsaved edits.
- **Unknown workstream status**: workstreams with a status outside `active`, `paused`, or `done` now show an "unknown status" badge in the Web UI and can be fixed in place.

## 2.1.1 - 2026-12-14

### Changed
- **Faster CLI cold start**: release binaries ship ReadyToRun-precompiled without single-file decompression overhead, cutting typical CLI latency by ~5x (e.g. `tacit status` from ~180–190 ms to ~35–37 ms on macOS).
- **Bypass system proxy for loopback requests**: `tacit` CLI calls to `127.0.0.1` skip system proxy detection, eliminating extra Windows WinINet startup overhead.

## 2.1.0 - 2026-12-14

Renames the project to TacitContext, splits Pages and Raw search pipelines, introduces pluginized transcript capture, and rebuilds the desktop Web console.

> [!IMPORTANT]
> **Breaking:** Project renamed to **TacitContext** (`memory/` → `context/`, `memory.path` → `context.path`); mixed `tacit search` split into `page search` and `raw search`; `pages/` narrowed to 3-key evergreen files edited directly; built-in transcript parsers replaced by external `clients[].capture` plugins; v1 compatibility removed.
> **Upgrade:** Rename `~/.tacit/memory` to `~/.tacit/context`, update `config.yaml` (`context.path` and `clients[].capture`), and copy needed reference plugins from `plugins/capture/`.

### Added
- **Upgraded `tacit raw search`, `list`, and `show`**: added metadata pre-filters (`--machine`, `--client`, `--cwd`, `--since`, `--until`), zero-model `--fast` lookup, temporal-preference ranking, role-split chunking, and clean Markdown `raw show` output with `--to`, `--tail`, and folded `[N tools]`.
- **Raw maintenance commands**: `tacit raw scan` adds `--client`, `--rescan`, and per-client error details; added machine-scoped `tacit raw clear [<id>] [--client <name>] --yes` (`POST /api/raw/clear`).
- **Contextual Pages search and referenced pages**: Pages search indexes `title` + `summary` prefixes and returns 1-based line ranges (`#L<from>-<to>`) with `Links:`; `tacit ws show` expands summaries of referenced `[[slug]]` pages.
- **CLI ergonomics, `tacit restart`, and stronger `tacit check`**: added in-process `tacit restart`, standardized `--json` across commands, expanded `tacit status`, and enforced 3-key page headers, `[[slug]]` link checks, and secret scanning in `tacit check`.
- **Rebuilt light/dark desktop Web console**: replaced the WebGL2 paper UI with a `shadcn/ui` + Tailwind CSS v4 console supporting Light/Dark/System themes across 7 fixed views (`Overview`, `Persona`, `Workstreams`, `Pages`, `Raw`, `Settings`, `About`).

### Changed
- **Renamed to TacitContext and `context/`**: renamed the project to **TacitContext** (CLI remains `tacit`), the curated repo from `memory/` to `context/`, and `memory.path` to `context.path`.
- **Evergreen 3-key Pages and direct editing**: narrowed `pages/<slug>.md` frontmatter to `title`, `summary`, and `updated`; removed `tacit page new/update/corroborate/supersede/history/get` and write-time model gating in favor of direct file edits + `tacit check`.
- **Independent Pages and Raw search pipelines**: replaced mixed `tacit search` (`POST /api/search`) with `tacit page search` (`POST /api/pages/search`) and `tacit raw search` (`POST /api/raw/search`).
- **Pluginized transcript capture (`clients[].capture`)**: replaced built-in parsers and `clients[].format` with Capture Plugin Protocol v1, zero-dependency Python 3 reference plugins (`claude.py`, `omp.py`, `antigravity.py`), and `state/capture.db` watermarks.

### Removed
- **v1 legacy compatibility**: dropped retired v1 write-journal replay branches, legacy commit-history parsing, and v1 layout checks.

## 2.0.1 - 2026-12-12

> [!IMPORTANT]
> **Breaking:** Replaced `tacit rules`/`review` with read-only `tacit persona <domain>`, retired `candidates.md` approval and Persona duplicate gating, and replaced `tacit ws set/log/status` with `tacit ws new` and `tacit ws update`.

### Changed
- **Single-command read-only Persona CLI**: replaced `tacit rules` and `tacit review` with `tacit persona <domain> [--client <name>]`.
- **Retired `candidates.md` approval flow**: removed `candidates.md` staging/review, Persona duplicate checking, `/api/rules*`, `/api/candidates*`, and the Today sticky-note board; domain queries moved to `GET /api/persona/{domain}`.
- **Simplified Workstream CLI and write API**: replaced `ws set`/`log`/`status` with atomic `tacit ws new` and `tacit ws update` (`POST /api/workstreams` and `PUT /api/workstreams/{name}`), and grouped `ws list` as `active` → `paused` → `done`.
- **Direct file editing for `persona.md` and custom workstream sections**: agents edit files directly with `tacit check` validation and automatic file-watcher refresh; offline `tacit guide` prints the resolved `memory/` path.
- **Workstream `## Log` cap reduced to 4**: rolling log retention changed from 10 to 4 entries (older entries remain in Git history).
- **Smooth v2.0.0 repository transition**: `tacit check` ignores leftover `candidates.md`, and conflict replay skips retired rule/review ops while keeping legacy workstream ops intact.

## 2.0.0 - 2026-12-10

Major v2 release rebuilding the system around dual-repo white-box Markdown memory, a pure CLI with managed context blocks, single-shot decision-gated retrieval, automatic transcript capture, and a paper-desk Web UI.

> [!IMPORTANT]
> **Breaking:** Replaced the MCP server and Skill symlinks with the `tacit` CLI and managed context blocks, removed `models.reranker`, login passwords, and built-in zip/WebDAV backups, and changed repository layout and `config.yaml`.
> **Upgrade:** Migrate existing v1 data to the v2 layout, update `config.yaml`, and verify with `tacit check`.

### Added
- **Dual-repo four-layer memory**: split curated Markdown (`memory/`: Persona, Workstreams, flat Pages) and redacted transcripts (`raw/`) into two private Git repositories.
- **One-step write gatekeeper and secret blocking**: new pages and rules run a single duplicate check before writing while blocking suspected secrets.
- **Automatic multi-client transcript capture**: background capture for Claude Code, Oh My Pi (`omp`), and Antigravity (`agy`) with native title extraction, subagent filtering, and credential redaction.
- **Paper-desk Web UI**: redesigned into Today, Memory, and Settings views with a folded-paper icon, self-hosted fonts, and a configurable WebGL2 paper surface.
- **Four-target prebuilt packages**: added native `linux-arm64` releases alongside `osx-arm64`, `win-x64`, and `linux-x64` with automated Homebrew and Scoop updates.

### Changed
- **Pure CLI with managed context blocks**: replaced HTTP MCP and client Skill symlinks with `tacit` CLI commands and `{machine,client|client}`-scoped `<!-- tacit:begin ... -->` blocks.
- **Two-layer hybrid retrieval without a reranker**: removed `models.reranker`; searches fuse up to 16 candidate chunks scored alongside `none` in one decision-model call (default `abstainThreshold = 0.85`).
- **Private-network-only service setup**: removed login passwords, built-in backups, and prompt overrides; binds for loopback and private networks only, starts without configured models, and supports inline probing and in-process restart.
- **Rate-limit-free update checks**: resolves the latest release server-side via GitHub's `releases/latest` redirect with a 5-hour cache.

## 1.1.0 - 2026-11-22

Adds explicit page evolution (`supersedes`), 1-hop graph recall, transparent Recall Trace inspection, and adaptive retrieval gating.

### Added
- **Explicit page evolution (`supersedes`) and 1-hop graph recall**: detail pages support cycle-checked `supersedes` headers, and `recall` performs bounded 1-hop expansion along `supersedes` and `related` links with overturned status annotations.
- **Transparent Recall Trace and page evolution UI**: Recall Trace shows graph-expansion badges, overturned states, raw vs. final scores, and cutoff reasons; detail pages show `Superseded by`, `Supersedes`, and `Related` links.
- **Expanded 92-query benchmark suite**: added stress queries and `supersedes` chains, raising `Qwen3-0.6B` reference results to 100.0% Recall@5, 0.967 MRR, and 52.9% negative abstention.

### Changed
- **Ranking favors current decisions and detail pages**: active replacements outrank overturned decisions, and general searches prioritize detail pages with gentle recency decay on activities only.
- **Two-layer adaptive gating**: raised default `retrieval.minRerankScore` from `0.001` to `0.20` and added relative-to-best score cutoffs and activity slot caps.

## 1.0.1 - 2026-11-22

### Added
- **Automated package manager releases**: stable tags now update the Homebrew tap and Scoop bucket automatically.
- **Retrieval and performance benchmarks**: added an in-repo benchmark harness (`recall` and `perf`), a 38-page / 78-query built-in corpus, and `docs/benchmarks.md`.
- **Documentation**: updated README and upgrade guides covering Homebrew/Scoop setup, auxiliary models, and benchmark baselines.

### Changed
- **Faster local vector search and indexing**: streamed zero-copy SIMD cosine scanning and batched index sync cut 10,000-unit vector search latency by ~4x (to ~7.7 ms P50) and per-query allocations from ~46 MB to ~33 KB.

## 1.0.0 - 2026-11-21

First public release of TacitMemory, a local-first personal memory system for AI coding clients over MCP.

### Added
- **Structured Markdown memory**: plain-text Git repository under `~/.tacit/memory` with persona, workstreams, topic pages, and monthly activity logs.
- **Cross-client MCP service**: single local HTTP server supporting multiple AI coding clients concurrently with one-command binding presets and generated skills.
- **Hybrid retrieval and consolidation**: local full-text, vector, and rerank search paired with LLM-assisted judgment and consolidation workflows.
- **Web UI**: built-in management console with dashboard, recall trace inspection, memory browser, prompt editor, and settings.
- **Backup and multi-machine sync**: automated local backups, optional WebDAV backups, and Git-based multi-machine synchronization.
- **Prebuilt binaries**: self-contained releases for `win-x64`, `osx-arm64`, and `linux-x64` with SHA-256 checksums and build provenance attestations.
