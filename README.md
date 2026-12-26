<div align="center">
  <img src="docs/images/logo.png" width="84" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>A personal cross-client AI context layer — plain Markdown + private Git, quiet by default, retrieved on demand via CLI.</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
  </p>
</div>

| | Light | Dark |
| :---: | :---: | :---: |
| **Overview** | ![Overview — Light theme](docs/images/screenshots/overview-light.png) | ![Overview — Dark theme](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — Light theme](docs/images/screenshots/pages-light.png) | ![Pages — Dark theme](docs/images/screenshots/pages-dark.png) |

## Why TacitContext

Rather than relying on fragile background summarization pipelines to guess what to remember, TacitContext keeps long-term context in **plain Markdown + Git**. As frontier models keep improving, judgment stays with your primary agent—searching and reading on demand—while your context remains durable across model and client churn.

TacitContext separates your long-term context into **two user-owned, transparent, private Git repositories** (`context/` for curated rules, workstreams, and knowledge pages; `raw/` for redacted session transcripts):

| Dimension | Built-in Client Auto-Memory | Memory Plugins / Memory Servers | Manual `CLAUDE.md` + Notes | **TacitContext** |
| :--- | :--- | :--- | :--- | :--- |
| **Cross-client & portability** | Locked into a single client | Tied to specific protocols or servers | Manual copy and sync across tools | **Private Git repos, per-machine/client projection, switch tools anytime** |
| **Context hygiene** | Injects speculative snippets each turn | Hook-driven per-turn injection adds noise | Grows over time, bloats resident prompt | **Thin static managed block only; everything else retrieved via `tacit` CLI** |
| **Transparency & control** | Black-box writes, hard to audit | Background LLM rewrites cost tokens and drift | Plain text, lacks structural checks | **Plain Markdown + Git history; `persona.md` edits require consent; zero background LLM rewrites** |
| **Transcript safety net** | Relies on vendor summaries | Background extraction loses verbatim detail | No auto-archiving or cross-client lookup | **Plugin-driven redacted `raw/` archive with semantic + zero-model lexical search** |

> **Who it is for & scope**: Built for individual developers who want to **switch AI clients and models freely without vendor lock-in**, care about context hygiene, and prefer **transparent co-governance** of long-term rules and knowledge alongside their agent. Designed for single-user local or trusted private-network use—not multi-user memory backends or zero-touch automatic memory.

## Quick Start

Prebuilt releases ship as self-contained single-process binaries (`osx-arm64`, `win-x64`, `linux-x64`, `linux-arm64`). The core service only requires `git` on your `PATH`; see [`docs/operations.md`](docs/operations.md) for multi-machine Git sync, background daemons, and full configuration.

> **Or ask your AI agent to set it up** by sending this prompt:

```text
Read the README and linked docs at https://github.com/kearril/tacit-context, install TacitContext on this machine, and configure `tacit serve` to run in the background; confirm with me before writing model endpoints, Git remotes, or client configuration.
```

### 1. Install

Install `tacit` via a package manager, or download the archive for your platform from [Releases](https://github.com/kearril/tacit-context/releases):

```bash
# Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
brew install kearril/tap/tacit

# Scoop (Windows x64)
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

### 2. Initialize and start the service

```bash
tacit init
tacit serve
```

### 3. Configure clients and verify

1. Open the local Web UI at `http://127.0.0.1:18888/` (loopback and private-network sources only), add your clients (each with its own `contextFile`, e.g. `~/.claude/CLAUDE.md`), and optionally fill in an **embedding model** (OpenAI Embeddings-compatible API) and a **decision model** (TypeSafe System One protocol or Cloudflare `clef`), then probe them; or edit `~/.tacit/config.yaml` directly (see [`docs/operations.md`](docs/operations.md)). The service starts cleanly without models configured—rule projection, workstream read/write, and `tacit raw find` work immediately.
2. Open each client's `contextFile` and confirm the `<!-- tacit:begin ... -->` managed block is present.

```bash
tacit status   # Service health, dual-repo sync, client injection, and vector coverage
tacit check    # Offline check for config, Markdown format, [[slug]] links, and leaked secrets
tacit probe    # Probe configured embedding and decision model endpoints
```

<details>
<summary>Optional: Enable automatic transcript capture plugins (recommended)</summary>

Package managers and release archives do not bundle capture plugins. Transcript capture is driven by external plugins (language-agnostic, see [`docs/capture-plugins.md`](docs/capture-plugins.md)), so when a client changes its log format you only update the local script instead of waiting for a new TacitContext release.

Three zero-dependency Python 3 reference scripts (`claude.py`, `omp.py`, `antigravity.py` for Claude Code, Oh My Pi, and Antigravity CLI) are provided in [`plugins/capture/`](plugins/capture/). Download the scripts you need into `~/.tacit/plugins/` and set each client's `capture` command in `config.yaml` or the Web settings page to archive redacted transcripts into `raw/`—browsable in the Web UI and searchable via `tacit raw find` even before configuring auxiliary models.

</details>

## How It Works

<p align="center">
  <img src="docs/images/workflow.svg" width="100%" alt="TacitContext workflow architecture: AI clients read a thin static managed block and retrieve on demand through the tacit CLI and local single-process service backed by two private Git repositories (context/ and raw/)" />
</p>

Capture, indexing, managed-block projection, and dual-repo Git sync run automatically in the background; rule curation, workstream handoffs, and knowledge pages are co-governed by you and your primary agent across **four context layers** (in daily use, just talk to your agent naturally—no commands to memorize):

- **Persona** (`context/persona.md`) — Long-term rules, defaults, capabilities, and trigger-based domain rules. Filtered per machine and client, projecting only core rules and domain triggers into the managed block; detailed domain rules load on demand via `tacit persona <domain>`. **Edits to `persona.md` always require your explicit consent.**
- **Workstreams** (`context/workstreams/<slug>.md`) — Background, conventions, current state, and a rolling handoff log for ongoing work. Active workstreams keep a one-line summary in the managed block; switch clients or machines and pick up immediately via `tacit ws show <name>`.
- **Pages** (`context/pages/<slug>.md`) — Your evergreen personal knowledge base (decisions, troubleshooting notes, research takeaways) with `[[slug]]` links. Never auto-injected; searched and read on demand through the dedicated Pages pipeline.
- **Transcripts** (`raw/`, redacted JSONL) — Automatically archived by capture plugins across clients and machines, with mandatory host-side secret redaction before writing. **Never auto-injected**; serves strictly as a fallback safety net.

> **Bonus usage (read-only sharing with web & mobile AI clients)**: Because `context/` is a lean, secret-checked, plain Markdown private Git repository separate from `raw/`, you can also connect its remote directly to web chat or mobile AI clients that support reading private GitHub repositories (such as Claude, ChatGPT, Gemini, Grok Bot, or Muse) as read-only high-level background. Connect only `context/`—never `raw/`—and keep edits and write-backs in your local clients and Git workflow.

### What It Looks Like in Practice

**Managed block in a client's instruction file** (thin static index and core rules only; everything outside the block is preserved byte for byte):

```markdown
<!-- tacit:begin managed by TacitContext; do not edit here -->
Machine: dev-box — Primary workstation

## Must
- Always provide an executable rollback plan before altering database schemas.

## Domains
When one applies, run `tacit persona <domain> --client claude` and follow its rules.
- db-migration: When writing data migration scripts or changing production indexes

## Workstreams
When the work enters one, run `tacit ws show <name>` first.
- query-latency: Bring event table P99 query latency back under 100ms

## Context
- ...
<!-- tacit:end -->
```

**On-demand retrieval via `tacit` CLI** (compact cards with exact line ranges and outgoing links):

```text
$ tacit page search "PostgreSQL connection pool exhausted"
1. pages/postgres-slow-query.md#L5-18  (2026-10-06)  PostgreSQL Connection Pool Exhaustion and Slow Query Backlog
   Summary: Peak-hour API P99 latency spiked from 40ms to 8.5s with NpgsqlException pool exhaustion...
   Match: Sorted pg_stat_statements by total_exec_time and found event_logs at 12M rows missing a composite index...
   Links: pages/cloud-snapshot-backup.md, pages/incremental-watermark.md

$ tacit raw find "statement_timeout" --since 30d
1. raw:a1b2c3d4#L28-41  (2026-10-06 · dev-box/claude · api-service)  Investigate peak-hour pool timeouts
   Match: user: API started throwing connection pool exhausted at 9 AM ... [3 tools] ... assistant: Set statement_timeout = '15s' on the app role to cut off runaway queries.
```

## Benchmarks

TacitContext runs **zero background LLM rewrites**. A single semantic lookup combines the embedded local engine (SQLite FTS5 + in-memory SIMD vectors) with one probabilistic gating pass (up to 16 candidates for Pages, up to 24 controlled multi-chunk slots for Raw, selecting or abstaining in a single call). Measured baseline under **single-turn static retrieval without pre-filters** (local `0.6B` embedding model `microsoft/harrier-oss-v1-0.6b` + decision model TypeSafe `jev-1.14.0`, `abstainThreshold = 0.85`):

- **High signal-to-noise, zero false-clue misses**: Across all 458 positive questions in LongMemEval-S, **0 (0.0%)** returned non-empty results missing the target session—whenever the gate did not abstain, the target was hit 100% of the time, with `95.6%` `Hit@1` and `90.0%` `All@5` (and only `2.6%` conservative abstention).
- **Chunk-level accuracy on long coding transcripts**: On `coding-raw` (covering topic drift, 3,000+ char replies, and late reversals), session recall is `100.0%`, chunk-level `ChunkHit@1` reaches `87.0%`, and model-free `raw find` hits `100.0%`.
- **Millisecond local engine**: On Apple Silicon with 2,000 chunks (1024-dim vectors), FTS5 P50 is `0.34 ms`, hybrid recall P50 is `4.64 ms`, and end-to-end local pipeline P50 is `4.68 ms`.

| Dataset | Size | Recall@5 | Hit@1 | All@5 | MRR | False Abstain |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| Built-in dual-pipeline (`own`) | 92 (73 pos / 19 neg) | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| Coding transcripts (`coding-raw`) | 28 (23 pos / 5 neg) | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S (raw transcripts) | 487 (458 pos / 29 neg) | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo (long raw transcripts) | 1,982 (all pos) | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

These figures reflect the single-turn static lower bound; in practice, your primary agent can combine metadata pre-filters (`--since` / `--cwd` / `--client`), follow `[[slug]]` links, or run `tacit raw find` across multiple turns. Full category breakdowns, threshold sweeps, and reproduction steps are in [`docs/benchmarks.md`](docs/benchmarks.md) (Chinese).

## Documentation

The documentation in `docs/` is currently written in Simplified Chinese:

- [`docs/design.md`](docs/design.md) — Core architecture: four-layer model, isolated dual-pipeline retrieval, managed-block projection, dual-repo sync, and security boundaries
- [`docs/operations.md`](docs/operations.md) — Data layout, file format reference, `config.yaml` options, multi-machine sync, maintenance, troubleshooting, and packaging
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Language-agnostic Capture Plugin Protocol v1.1 and zero-dependency Python 3 reference scripts
- [`docs/development.md`](docs/development.md) — Assembly boundaries, plugin & frontend conventions, and testing seams
- [`docs/benchmarks.md`](docs/benchmarks.md) — Retrieval recall and local performance baselines with reproduction steps
- [`CHANGELOG.md`](CHANGELOG.md) — Release history ([简体中文](CHANGELOG.zh-CN.md))

## License & Feedback

Licensed under the [Apache License 2.0](LICENSE). Questions, bug reports, and suggestions are welcome via [GitHub Issues](https://github.com/kearril/tacit-context/issues).
