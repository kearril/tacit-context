# Changelog

**English** · [简体中文](CHANGELOG.zh-CN.md)

All notable user-visible changes are recorded here starting from `1.0.0`. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

Each release uses a `## <version> - <date>` heading; upcoming changes live under `## Unreleased`. Major and minor releases open with a one-sentence summary, breaking changes or required migration steps sit in a top `> [!IMPORTANT]` callout, and entries are grouped under `Added`, `Changed`, `Deprecated`, `Removed`, `Fixed`, and `Security`.

## 2.6.1 - 2027-01-02

### Changed
- **Separated vector cache and faster local search (Schema v6)**: moves stored vectors into a dedicated `cache/vectors.db` with an in-memory vector and term-frequency index, cutting 10k-chunk local search latency by over 10x and heap allocations by nearly 99%; the first upgrade rebuilds `cache/index.db` and populates `cache/vectors.db` automatically without touching `state/capture.db`, and subsequent text-index rebuilds preserve cached vectors while `raw find` excludes synthetic context prefixes.
- **Idle-gap chunking, head-tail tool indexing, and cleaner lexical recall**: splits long transcripts at 1-hour idle pauses, samples both early and late tool actions in long sessions, stops oversized replies from crowding out other turns, and keeps standalone digits searchable while ignoring ubiquitous terms and synthetic speaker labels.
- **Same-day timestamps and balanced ranking in `raw search`**: includes local `HH:mm` timestamps in candidate excerpts and prioritizes direct answers over newer passing mentions, preferring newer entries only when they supersede an earlier conclusion.
- **Corpus-weighted `raw search` excerpts and bilingual sentence boundaries**: anchors 320-character previews using corpus term rarity and query coverage, aligning long-turn splits and excerpt boundaries on Chinese and English sentence punctuation.
- **Direct turn-based `raw locate` over JSONL transcripts**: scans the target session's JSONL file directly by logical turn with zero index lag, reporting the shortest matching line range per turn and local relevance ranking under `--sort relevance`.
- **Improved `raw search` lexical tokenization and English stop-word filtering**: splits punctuated non-CJK terms into independent tokens and filters high-frequency English stop words with automatic fallback on all-stopword queries, reducing false candidates on long English prompts.

### Fixed
- **Windows tray High DPI clarity**: embeds a Per-Monitor V2 DPI awareness manifest into `tacit-tray.exe` with a runtime fallback so tray menus and dialogs render sharply across high-DPI and mixed-scale displays.

## 2.6.0 - 2026-12-31

Makes the `context/` layer read-only in the CLI with direct file editing, dedicates derived indexing and dual-model search exclusively to `raw/` transcripts, and upgrades Pages and Workstreams directory grouping, bidirectional navigation, and Web console views.

### Added
- **Workstream-folded Pages catalog and views (`tacit page list` / `GET /api/pages`)**: folds workstream-linked pages into per-workstream counts and summaries while expanding standalone pages by default, and adds mutually exclusive `--ws <name>` (expand one workstream) and `--all` (flat deduplicated list with trailing `[ws]` tags) views with bare `<slug>` identifiers and untruncated summaries.
- **Lightweight workstream status endpoint (`PUT /api/workstreams/{name}/status`)**: updates `active`, `paused`, or `done` status for the Web console and repairs missing or invalid `status` values in place while preserving other frontmatter and body content verbatim, then commits and refreshes managed blocks.

### Changed
- **Structured Page and Workstream reader cards (`tacit page show` / `tacit ws show`)**: `page show` prints title, updated date, and summary above the body with outgoing links and backlinks below; `ws show` restores status and summary headers and lists referenced pages by bare `<slug>`.
- **Derived index dedicated to `raw/` transcripts (Schema v3)**: `cache/index.db` and `tacit reindex` / `POST /api/reindex` index and report transcripts only, rebuilding automatically on upgrade without touching `state/capture.db` cursors, while editing `pages/` commits and syncs without triggering embedding calls or client managed-block refreshes.
- **Upgraded Pages, Workstreams, and Overview views in the Web console**: Pages render as single rows with workstream badges, workstream/standalone scope filters, and clickable outgoing links and backlinks; Workstreams surface and repair missing frontmatter status in one click; the Overview vector coverage ring displays an empty placeholder when zero sessions are indexed.
- **Aligned managed blocks and built-in offline guides (`tacit docs`)**: unifies maintenance of `persona.md`, `workstreams/`, and `pages/` around native file edits, adds periodic `pages/` and workstream hygiene to `how-to-use`, and aligns `how-to-search`, `how-to-write`, and managed-block wording with current command contracts and reload boundaries.
- **Compact single-session `raw locate` output and trimmed `raw outline` / `raw show` hints**: `raw locate` now prints a single session header once above compact `#L` hit entries with per-hit dates only on multi-day mismatches and real short handles in empty hints; removes the static footer from `raw outline` and redundant `--full` from single-message truncation markers.
- **Consistent `raw` transcript ID validation and strict JSON request bodies**: `raw show`, `outline`, `locate`, and `clear` uniformly reject malformed IDs, path traversal, and disallowed `#L` ranges with HTTP `400` and CLI exit code `2` (`raw clear` validates ID before checking `--yes`), and all remaining top-level HTTP JSON request bodies now disallow unknown fields.

### Removed
- **Pages semantic search and legacy graph route**: removes `tacit page search`, `POST /api/pages/search`, `GET /api/graph`, and the `--verbose` / `--limit` flags on `tacit page list`.
- **CLI workstream write commands and routes**: removes `tacit ws new`, `tacit ws update`, `POST /api/workstreams`, and `PUT /api/workstreams/{name}` in favor of editing `workstreams/<name>.md` directly.
- **Redundant `raw` CLI flags**: removes `tacit raw list --month` (and `GET /api/raw`'s `month` query param in favor of local-timezone `--since` / `--until`) and CLI `tacit raw show --from` / `--to` / `--limit` (favoring `#L<from>[-<to>]` and `--tail`, while `GET /api/raw/lines` retains pagination query parameters).

### Fixed
- **Long-chunk `raw search` excerpt anchoring**: switches 320-character `Match:` previews to a multi-term densest-window scorer and restricts `[N tools]` placeholder fallback strictly to tool-matched results, preventing previews from drifting onto isolated early words or tool placeholders.
- **`omp` capture plugin action coverage and noise filtering**: records `eval` tool call summaries and drops punctuation-only or single-character placeholder assistant text paired with tool calls.

## 2.5.2 - 2026-12-28

> [!NOTE]
> Upgrading from an earlier desktop tray setup that registered an OS background service (such as the Windows `\TacitContext\Service` scheduled task)? Run `tacit service uninstall && tacit service install --tray` once after updating to switch cleanly to tray-managed mode. Headless servers using `tacit service install` (without `--tray`) need no changes.

### Changed
- **Decoupled tray login autostart across platforms**: `tacit service install --tray` and the **Start at Login** checkbox now manage only `tacit-tray` autostart on Windows, macOS, and Linux, without installing or removing OS background services, starting or stopping the backend, or altering Quit behavior.
- **No console window and faster responses on Windows**: `tacit-tray.exe` now launches `tacit.exe serve` directly without a console window, checks port listeners directly to eliminate multi-second polling lag, probes status before displaying the tray icon so running services do not flash **Stopped**, and shows immediate **Starting… / Stopping… / Restarting…** states.
- **Non-blocking Windows update and error notifications**: replaces modal update dialogs on Windows with native tray banner notifications that keep the menu responsive and open the release page on click, and logs tray failures to `logs/tray.log`.

### Fixed
- **Windows tray tooltip and autostart validation**: keeps hover tooltips updating dynamically on state changes, stops reporting empty, malformed, or deleted Windows Run entries as active autostart, and ensures `tacit service uninstall` removes stale tray autostart entries.
- **Windows default data directory mismatch**: resolves `~/.tacit` from `USERPROFILE` before `HOME` in `tacit-tray`, matching the CLI when launched from shells that override `HOME`.
- **Restart status label and timeout cleanup**: keeps the tray label on **Restarting…** throughout tray-managed restarts, and stops unready `tacit serve` child processes if startup times out.

## 2.5.1 - 2026-12-28

### Fixed
- **Windows tray falsely reporting port in use on startup**: widened loopback connection timeouts and separated response timeout handling so stopped services start automatically instead of showing a port conflict.
- **Windows tray executable icon**: embeds the TacitContext brand icon into `tacit-tray.exe` for Explorer, Task Manager, and startup entries.
- **Windows non-ASCII root data paths in tray**: fixed a crash when `TACIT_HOME` resides directly under a drive root with non-ASCII characters.
- **macOS menu bar icon missing on macOS 27**: launches `tacit-tray` directly from `~/Applications/TacitContext.app` with `LSEnvironment` for custom `TACIT_HOME` paths and refreshes LaunchServices registration on install so the menu bar item stays attached.

## 2.5.0 - 2026-12-28

Adds a cross-platform system tray, user-level background service management with automatic first-run initialization, progressive long-session reading with short handles, a redesigned Nord Web console, and upgraded raw retrieval and redaction.

### Added
- **Cross-platform system tray (`tacit-tray`)**: ships a native tray companion across macOS, Windows, and Linux (zero GTK dependencies on Linux) with automatic service ownership detection, OS locale switching, quick links to the console, folders, and logs, native update alerts, `tacit tray`, and `tacit service install --tray` login autostart (including a `~/Applications/TacitContext.app` launcher on macOS).
- **User-level background service management (`tacit service`)**: registers, starts, stops, restarts, and inspects background services without admin rights on macOS, Linux, and Windows, alongside loopback-only graceful shutdown via `POST /api/shutdown`.
- **Automatic first-run initialization**: `tacit service install` and `tacit-tray` initialize the home directory and both private Git repositories when `config.yaml` is missing, logging initialization failures to `logs/tray-init.log` and surfacing them in the tray tooltip.
- **Progressive long-session reading (`tacit raw outline` / `raw show --around`)**: adds a zero-model session map by logical turn, turn-based expansion around target lines, and folding for oversized entries and consecutive tool calls.
- **In-session lookup and enhanced lexical search (`tacit raw locate` / `raw find`)**: lists all matching chunks within a single session, and adds ASCII trailing prefix wildcards, per-session hit counts, and inline `Tool:` lines to `raw find`.
- **Deterministic 8-character short handles (`raw:<hash8>`)**: displays compact handles across raw listings and search results while still accepting full canonical paths, returning `409` with candidates on ambiguous prefixes.
- **Confidence scores and secondary anchors (`tacit raw search`)**: surfaces integer confidence percentages at the front of each card and appends `Also: #Lfrom-to` when a second chunk from the same session also scores strongly.
- **Per-client capture observability**: persists each client's last scan time, last new/updated transcript time, and redacted last error, surfacing failures with direct log links in `tacit status`, the Web Overview, and client cards.
- **Built-in usage guide (`tacit docs how-to-use`)**: adds an offline guide covering core concepts and daily workflow, and updates managed blocks to direct agents to it on usage questions.
- **Interactive terminal formatting and progress indicators**: renders semantic icons, a vector progress bar in `tacit status`, CJK-aware borderless tables, light coloring, and `stderr` spinners in interactive terminals while keeping piped and `--json` output plain text.

### Changed
- **Web console redesign**: adopts the Nord light and dark palette, rebuilds Overview as a single-screen dashboard with an activity heatmap, vector coverage ring, quick actions, client cards, and a segmented breakdown matrix, moves Settings to a grouped sidebar with hover tooltips, and adds a top-bar update pill.
- **Web reading, mobile layout, and loading speed**: adds syntax highlighting, KaTeX math, external link indicators, and floating navigation rails, supports bottom navigation, single-pane list/detail views, and horizontal heatmap scrolling on phones, and speeds up route switching and initial load with lazy loading.
- **Model-free and single-model fallback on `page search` and `raw search`**: returns available lexical or unreranked results instead of `503` when embedding or decision models are unconfigured, distinguishing `not configured` from `unavailable` in `notes`.
- **Schema v2 derived index and raw retrieval improvements**: chunks transcripts along logical turns to improve long-session multi-chunk lookup and recall, rebuilding `cache/index.db` automatically on upgrade without touching `state/capture.db` cursors.
- **Raw capture redaction powered by Gitleaks rules**: expands coverage for common tokens, authorization headers, URL credentials, and short assignments, skipping a client's run without advancing cursors if redaction fails.
- **Two-level `help` layout and `tacit docs` command group**: flattens all commands and core signatures in `tacit --help`, shows subcommand options in group help, and moves offline guides under `tacit docs how-to-use` / `how-to-search` / `how-to-write`.

### Removed
- **Secret detection on the `context/` side**: removes workstream write-time credential blocks, `tacit check` secret scanning, `--confirm-no-secret`, and the `confirmNoSecret` HTTP request field.
- **`tacit guide` command group**: replaced by `tacit docs how-to-*`; old invocations fail with exit code 2 as an unknown command.

### Fixed
- **Shell commands dropped by reference capture plugins**: fixed `claude.py`, `omp.py`, and `antigravity.py` dropping actual command strings when both a description and a command are present.
- **Cross-day sessions missed by `--until`**: aligned time filtering across `raw list`, `raw search`, and `raw find` to match session-interval intersection.
- **Horizontal text overflow in Web detail readers**: fixed wide code blocks or tables expanding detail containers and preventing dialogue paragraphs from wrapping within the viewport.
- **Capture plugin `stderr` redaction and Web scan feedback**: redacts plugin errors before writing to logs or status summaries, and reports both added and updated sessions or plugin failures in the Web scan toast.
- **Tray restart leaving the service stopped**: fixed clicking Restart in tray-managed mode stopping the child process without starting it back up.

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
