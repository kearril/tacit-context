<div align="center">
  <img src="docs/images/logo.png" width="84" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>An open-source personal long-term context manager for AI agents, backed by Markdown and private Git.<br />Share global rules, project progress, evergreen notes, and redacted past chats across agent clients and machines.</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&style=flat-square&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC?style=flat-square" alt="License" /></a>
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E?style=flat-square" alt="Platforms" />
  </p>
  <p>
    <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
  </p>
</div>

<br />

- **Yours, not locked to any tool**: Everything lives in two local private Git repositories — `context/` (plain Markdown rules, project progress, and notes) and `raw/` (redacted past chats). SQLite is strictly a rebuildable search cache.
- **Light in the prompt, exact on demand**: Only a thin managed section is maintained in each client's global `CLAUDE.md` / `AGENTS.md` (everything you write outside it stays untouched). Notes and past chats stay out of the window until needed and are read by line range.
- **No background LLM rewrites, quiet when nothing matches**: No background LLM summarizes or rewrites your notes; secrets are redacted with Gitleaks rules before saving. Search hits **0** missed positives across 458 answerable LongMemEval-S questions, with **1.74 ms** median local lookup over 10,000 history snippets.
- **Lightweight native runtime, external capture**: Ships as a single executable (only `git` is required at runtime) with native system trays on all three desktop OSes (zero GTK dependencies on Linux). Capture runs via external scripts so client log changes only require editing a script.

## Everyday Workflows

### 1. Start a new chat with your rules and environment already in place

Long-term preferences, hard boundaries, installed tools, and domain-specific rules live in `context/persona.md`. Tag entries by machine or client and TacitContext projects only the matching lines into each client's global `CLAUDE.md` / `AGENTS.md`. Longer domain rules keep only a one-line trigger in the global file and load on demand. **Editing `persona.md` always requires your explicit approval.**

### 2. Switch tools or machines and pick up where you left off

Each ongoing project or track has a file under `context/workstreams/<slug>.md` with background, conventions, current state, and a rolling log. Active items project a single-line summary into your global rule file so any agent can pull the full handoff when you resume the work.

### 3. Keep hard-won fixes and decisions easy to find again

Debugging notes, research summaries, and configuration facts live in `context/pages/<slug>.md` with `[[slug]]` links between notes. They take zero prompt space by default and need no search index; when needed, agents check the project and note lists first, then open the relevant note and its linked pages.

### 4. Look up past commands and conversations not yet promoted to notes

With capture scripts enabled, transcripts archive automatically into the separate `raw/` private Git repository (secrets replaced with `[REDACTED]` before writing). `raw/` is never injected automatically and supports three lookup modes: search by meaning (with match scores), exact keyword search (works without any AI model for commands and error messages), and a session outline to expand only the surrounding turns you need.

> **Read-only web access**: Because `context/` is compact and separate from `raw/`, connecting it to web or mobile AI clients that read private GitHub repositories gives them read-only background context (connect `context/` only; keep `raw/` local).

### What It Looks Like

The managed section written to a client's global rule file (such as `~/.claude/CLAUDE.md`):

```markdown
<!-- tacit:begin managed by TacitContext; do not edit here -->
Machine: dev-box — Primary workstation

## Must
- Provide an executable rollback plan before modifying database schemas.

## Domains
When one applies, run `tacit persona <domain> --client claude` and follow its rules.
- db-migration: When writing data migrations or tuning production indexes

## Workstreams
When the work enters one, run `tacit ws show <name>` first.
- query-latency: Bring event table P99 query latency back under 100ms
<!-- tacit:end -->
```

On-demand browsing and lookup (past chats return a short 8-character ID such as `raw:a1b2c3d4` and exact line numbers):

```text
$ tacit page list
By workstream (1)
  query-latency  active  1 page  Bring event table P99 query latency back under 100ms

Standalone (1)
  cloud-snapshot-backup  2026-10-02  Cloud snapshot backup policy — Daily incremental snapshots with 30-day retention

$ tacit raw search "why did we add statement_timeout to the app role" --since 30d
1. raw:a1b2c3d4#L28-41  (94% · 2026-10-06 · dev-box/claude · api-service)  Investigate morning pool timeouts
   Match: ... assistant: Set statement_timeout = '15s' on api_user to cut off runaway queries.
   Also: #L67-79

$ tacit raw outline raw:a1b2c3d4
T1  L2-11 [09:04]  user: Morning API requests are hitting connection pool exhausted, help locate the cause
    assistant (1.2k · 3 tools): Checked pg_stat_statements and identified three slow queries...
```

Expand neighboring turns with `tacit raw show raw:a1b2c3d4#L28-41 --around 1` (oversized entries and consecutive tool calls fold automatically), or run `tacit raw find "timeout*"` for exact keyword lookup.

## Installation & Quick Start

Prebuilt archives cover `osx-arm64`, `win-x64`, `linux-x64`, and `linux-arm64`. Only `git` on `PATH` is required at runtime.

> **Unsigned binaries**: Prebuilt binaries are not Apple-notarized or Windows code-signed (macOS builds use ad-hoc signing). Prefer `brew` or `scoop` to install; if downloading an archive directly from Releases, run `xattr -cr <extracted-dir>` on macOS or choose **More info → Run anyway** on Windows SmartScreen. Every archive ships with a `.sha256` checksum and GitHub build provenance attestation (`gh attestation verify <archive> --repo kearril/tacit-context`).

> **Let an AI agent set it up (recommended)**: Send the prompt below to an agent with shell access. It will install, start, connect your clients, and configure capture plugins while asking before writing model endpoints, remotes, plugin commands, or global rule files:
>
> ```text
> Read the README and linked docs at https://github.com/kearril/tacit-context, install and set up TacitContext as a background service on this machine, and configure transcript capture plugins for my clients (using plugins/capture/ or docs/capture-plugins.md). Ask before writing model endpoints, git remotes, plugin commands, or global rule files.
> ```

### Windows

```powershell
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

Open **TacitContext** from the Start menu to initialize, start the tray, and launch the background service automatically. Toggle Start at Login from the tray menu.

### macOS

```bash
brew install kearril/tap/tacit
tacit tray
```

Toggle Start at Login from the tray menu. To also create `~/Applications/TacitContext.app` (launchable from Spotlight) and register tray login autostart in one step, run `tacit service install --tray`.

### Linux

```bash
brew install kearril/tap/tacit
```

Or extract the matching release archive from [Releases](https://github.com/kearril/tacit-context/releases).

- **Desktop**: `tacit tray` (zero GTK dependencies; toggle Start at Login from the tray menu).
- **Headless server**: `tacit service install` (add `loginctl enable-linger $USER` to keep it running after logout).

### Connect Clients & Models

Open the local console `http://127.0.0.1:18888/` from the tray menu (direct access from this machine, LAN, or Tailscale only), and add each client's dedicated global rule file (such as `~/.claude/CLAUDE.md`) in Settings:

- **Both models recommended**: Configure an OpenAI Embeddings–compatible **embedding model** and a TypeSafe System One or Cloudflare `clef` **decision model**, then test the connection to enable semantic search over `raw/` with automatic abstention (returning empty rather than guessing). With only one model configured, search falls back to the available path; with no models configured, rule sync, project/note management, and keyword lookup over past chats (`raw find` / `raw outline` / `raw locate`) still work out of the box.

### Enable Automatic Transcript Capture (Recommended)

Connect capture scripts to archive past conversations from each client into `raw/` with mandatory secret redaction. The capture interface works with any language ([`docs/capture-plugins.md`](docs/capture-plugins.md)), so client log format changes only require editing local scripts. Three zero-dependency Python 3 reference scripts live in [`plugins/capture/`](plugins/capture/); copy them to `~/.tacit/plugins/` and point each client's `capture` command at them in Settings or `~/.tacit/config.yaml`:

| Reference script | Client | Default source path |
| :--- | :--- | :--- |
| `claude.py` | Claude Code | `~/.claude/projects` |
| `omp.py` | Oh My Pi | `~/.omp/agent/sessions` |
| `antigravity.py` | Antigravity CLI | `~/.gemini/antigravity-cli/brain` |

All three accept `--sessions-dir <path>` to override the default location. Scan times, new session counts, and errors appear on Overview and in `tacit status`.

### Start Using It

Once set up, ask a connected agent to read the built-in offline guide `tacit docs how-to-use` so it can walk you through your initial personal rules, ongoing projects, and everyday workflow:

```text
Run `tacit docs how-to-use` to read the built-in usage guide, and help me get started with TacitContext based on my connected clients.
```

## Web Console & System Tray

<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/screenshots/overview-dark.png" />
    <img src="docs/images/screenshots/overview-light.png" alt="TacitContext Web Console Overview" width="840" />
  </picture>
</div>

The local console at `http://127.0.0.1:18888/` uses Nord light and dark themes:

- **Overview**: Activity heatmap, transcript indexing progress, quick actions, and per-client capture status (errors link straight to logs).
- **Content views**: Browse personal rules (`Persona`), project progress (`Workstreams`, with status toggle), notes (`Pages`, filtered by project with clickable bidirectional links), and past chats (`Raw`), with syntax highlighting and math rendering.
- **Settings & mobile**: Manage clients, test model connections, and view logs, with automatic update alerts in the top bar; bottom navigation and single-pane switching on phones.

The bundled **`tacit-tray`** companion adapts its menu to your OS language (English / Chinese) and offers one-click start/stop, console/folder/log shortcuts, Start at Login, and update checks.

| Light | Dark |
| :---: | :---: |
| ![Pages — Light theme](docs/images/screenshots/pages-light.png) | ![Pages — Dark theme](docs/images/screenshots/pages-dark.png) |

## Benchmarks & Security Boundaries

Past-chat search combines local full-text and vector retrieval with lightweight result filtering, returning empty when nothing matches. Below is the **single-query, unfiltered** baseline (`microsoft/harrier-oss-v1-0.6b` + TypeSafe `jev-1.14.0`, default abstention threshold `0.85`):

| Dataset | Size | Recall@5 | Hit@1 | All@5 | MRR | Missed as Empty |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| Long coding chats (`coding-raw`) | 28 (23 answerable / 5 unanswerable) | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S | 487 (458 answerable / 29 unanswerable) | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo (very long) | 1,982 (all answerable) | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

- Across all 458 answerable LongMemEval-S questions, non-empty results that miss the target session are **0**; on the built-in long coding chat set, exact target passage accuracy is `87.0%` and keyword lookup (`raw find`) hits `100.0%`.
- **Real-world engineering archive reference** (200 real cross-client sessions covering bilingual discussions, long debugging chains, and multi-day threads; 80 queries, private corpus not published): top-1 session hit rate `94.5%`, exact target passage top-1 `81.8%`, keyword lookup `100.0%`, and `0.0%` answerable queries wrongly rejected.
- On Apple Silicon with 10,000 transcript snippets (1024-dim vectors), median local search latency is `1.74 ms` (P95 `1.96 ms`, full-text only `1.19 ms`).
- Full benchmark breakdowns, tuning comparisons, and reproduction steps are in [`docs/benchmarks.md`](docs/benchmarks.md) and [`benchmarks/experiments.md`](benchmarks/experiments.md).

Security boundaries: designed for single-user local or trusted private-network use only; allows direct connections from localhost, LAN, and Tailscale (ignoring proxy forwarding headers); redacts secrets with Gitleaks rules before writing `raw/`; modifying `persona.md` requires explicit user approval.

## Documentation & Feedback

- [`docs/design.md`](docs/design.md) — Core architecture, search pipeline, cross-client rule sync, and security model (Chinese)
- [`docs/operations.md`](docs/operations.md) — Directory layout, configuration, Git sync, background services & tray, troubleshooting, and packaging (Chinese)
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Transcript capture script protocol (v1.1) and Python 3 reference scripts (Chinese)
- [`docs/development.md`](docs/development.md) — Module layout, development conventions, and testing guide (Chinese)
- [`docs/benchmarks.md`](docs/benchmarks.md) — Search and latency benchmarks and reproduction steps (Chinese)
- [`CHANGELOG.md`](CHANGELOG.md) — Release history ([简体中文](CHANGELOG.zh-CN.md))

Licensed under the [Apache License 2.0](LICENSE). Issues and suggestions are welcome on [GitHub Issues](https://github.com/kearril/tacit-context/issues).
