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

- **Yours, not locked to any tool**: Everything lives in two local private Git repositories — `context/` (plain Markdown rules, workstreams, and notes) and `raw/` (redacted transcript JSONL). SQLite is strictly a rebuildable search cache.
- **Light in the prompt, exact on demand**: Only a thin managed section is projected into each client's global `CLAUDE.md` / `AGENTS.md` (text outside it stays byte-for-byte untouched). Notes and past chats stay out of the window until retrieved and read by line range.
- **No background LLM rewrites, quiet when nothing matches**: No background LLM summarizes or rewrites your notes; secrets are redacted with Gitleaks rules before archival. Single-turn search hits **0** missed positives across LongMemEval-S (458 positives) with **4.64 ms** P50 local hybrid recall.
- **Lightweight native runtime, external capture**: Ships as a self-contained single-process binary (only `git` is required at runtime) with native system trays on all three desktop OSes (zero GTK dependencies on Linux). Capture runs via language-agnostic external scripts so client log changes never wait on a core release.

## Everyday Workflows

### 1. Start a new chat with your rules and environment already in place

Long-term preferences, hard boundaries, installed tools, and domain-specific rules live in `context/persona.md`. Tag entries by machine or client and TacitContext projects only the matching lines into each client's global `CLAUDE.md` / `AGENTS.md`. Longer domain rules keep only a one-line trigger in the global file and load on demand. **Editing `persona.md` always requires your explicit approval.**

### 2. Switch tools or machines and pick up where you left off

Each ongoing project or track has a file under `context/workstreams/<slug>.md` with background, conventions, current state, and a rolling log. Active items project a single-line summary into your global rule file so any agent can pull the full handoff when you resume the work.

### 3. Keep hard-won fixes and decisions easy to find again

Debugging notes, research summaries, and configuration facts live in `context/pages/<slug>.md` with `[[slug]]` links. They occupy zero prompt budget by default and need no search index; when needed, agents scan the workstream-grouped catalog with `tacit page list`, then open a page along with its outgoing links and backlinks via `tacit page show <slug>`.

### 4. Look up past commands and conversations not yet promoted to notes

With capture scripts enabled, transcripts archive automatically into the separate `raw/` private Git repository (secrets replaced with `[REDACTED]` before writing). `raw/` is never injected automatically and supports three lookup modes: semantic search (with confidence percentages and secondary line hints), zero-model lexical search (prefix wildcards and inline tool hits), and a turn-by-turn outline to expand only the surrounding lines you need.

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

On-demand browsing and lookup (`raw/` returns deterministic 8-character `raw:<hash8>` handles and exact line numbers):

```text
$ tacit page list
query-latency (active, 1)
  postgres-slow-query  2026-10-06  PostgreSQL connection pool exhaustion and slow queries — Sorted pg_stat_statements on event_logs and added statement_timeout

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

Open the local console `http://127.0.0.1:18888/` from the tray menu (loopback and private networks only), and add each client's dedicated global rule file (such as `~/.claude/CLAUDE.md`) in Settings:

- **Both models recommended**: Configure an OpenAI Embeddings–compatible **embedding model** and a TypeSafe System One or Cloudflare `clef` **decision model**, then probe them to unlock semantic transcript recall with abstention gating for `raw/`. With only one model configured, `raw search` runs along the available path and notes the reason in `notes`. With no models configured, rule projection, `workstreams/` / `pages/` browsing (direct file reads across `context/`), and `raw find` / `raw outline` / `raw locate` work out of the box.

### Enable Automatic Transcript Capture (Recommended)

Connect capture scripts to archive past conversations from each client into `raw/` with mandatory secret redaction. The protocol is language-agnostic ([`docs/capture-plugins.md`](docs/capture-plugins.md)), so client log format changes only require editing local scripts. Three zero-dependency Python 3 reference scripts live in [`plugins/capture/`](plugins/capture/); copy them to `~/.tacit/plugins/` and point each client's `capture` command at them in Settings or `~/.tacit/config.yaml`:

| Reference script | Client | Default source path |
| :--- | :--- | :--- |
| `claude.py` | Claude Code | `~/.claude/projects` |
| `omp.py` | Oh My Pi | `~/.omp/agent/sessions` |
| `antigravity.py` | Antigravity CLI | `~/.gemini/antigravity-cli/brain` |

All three accept `--sessions-dir <path>` to override the default location. Scan times, new/updated session counts, and redacted errors appear on Overview and in `tacit status`.

### Start Using It

Once set up, ask a connected agent to read the built-in offline guide `tacit docs how-to-use` so it can walk you through your initial `persona.md`, workstreams, and everyday workflow:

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

- **Overview**: Activity heatmap, vector coverage ring, quick actions, per-client capture status (errors link straight to logs), and breakdown matrix.
- **Content views**: `Persona`, `Workstreams` (with status toggle), `Pages` (workstream tags, filtering, and clickable outgoing links/backlinks), and `Raw` with syntax highlighting, KaTeX math, external link indicators, and floating outline rails.
- **Settings & mobile**: Grouped client configuration, model probing, log viewer, and a top-bar update pill; bottom navigation and single-pane switching on phones.

The bundled **`tacit-tray`** companion adapts its menu to your OS language (English / Chinese) and offers one-click start/stop, console/folder/log shortcuts, Start at Login, and update checks.

| Light | Dark |
| :---: | :---: |
| ![Pages — Light theme](docs/images/screenshots/pages-light.png) | ![Pages — Dark theme](docs/images/screenshots/pages-dark.png) |

## Benchmarks & Security Boundaries

Semantic recall over `raw/` runs strictly local embedded retrieval (SQLite FTS5 + in-memory SIMD vectors) followed by a single probability gate (up to 24 slots), returning empty when nothing is relevant. Below is the **single-turn, unfiltered** static baseline (`microsoft/harrier-oss-v1-0.6b` + TypeSafe `jev-1.14.0`, `abstainThreshold = 0.85`):

| Dataset | Size | Recall@5 | Hit@1 | All@5 | MRR | False Reject |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| Long coding chats (`coding-raw`) | 28 (23 pos / 5 neg) | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S (raw only) | 487 (458 pos / 29 neg) | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo (raw only, very long) | 1,982 (all pos) | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

- Across all 458 positives in LongMemEval-S, non-empty results that miss the target session are **0**; on `coding-raw`, chunk-level `ChunkHit@1` is `87.0%` and zero-model `raw find` hits `100.0%`.
- On Apple Silicon with 2,000 chunks (1024-dim vectors), FTS5 P50 is `0.34 ms`, hybrid recall P50 is `4.64 ms`, and end-to-end local pipeline P50 is `4.68 ms`.
- Full category breakdowns, threshold sweeps, and reproduction steps are in [`docs/benchmarks.md`](docs/benchmarks.md).

Security boundaries: designed for single-user local or trusted private-network use only; accepts loopback and private-network peers directly and does not trust `X-Forwarded-For`; redacts secrets with Gitleaks rules before writing `raw/`; modifying `persona.md` requires explicit user approval.

## Documentation & Feedback

- [`docs/design.md`](docs/design.md) — Four-layer model, direct file reads, `raw/` retrieval pipeline, projection rules, dual-repo sync, and security boundaries (Chinese)
- [`docs/operations.md`](docs/operations.md) — Data layout, file formats, `config.yaml` reference, multi-machine sync, background services & tray, troubleshooting, and packaging (Chinese)
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Capture plugin protocol (v1.1) and Python 3 reference scripts (Chinese)
- [`docs/development.md`](docs/development.md) — Assembly boundaries, plugin/web conventions, and test seams (Chinese)
- [`docs/benchmarks.md`](docs/benchmarks.md) — Retrieval and latency baselines and reproduction steps (Chinese)
- [`CHANGELOG.md`](CHANGELOG.md) — Release history ([简体中文](CHANGELOG.zh-CN.md))

Licensed under the [Apache License 2.0](LICENSE). Issues and suggestions are welcome on [GitHub Issues](https://github.com/kearril/tacit-context/issues).
