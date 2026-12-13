<div align="center">
  <img src="docs/images/logo.png" width="88" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>A person-centered, cross-client, local white-box personal context layer. Stored as plain Markdown and redacted JSONL in local Git repositories, connected to any AI agent through a lightweight CLI and managed context blocks—delivering high-precision single-client context and seamless sharing across clients and devices.</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Bun-Web_UI-14151a?logo=bun&logoColor=fbf0df" alt="Bun" />
    <img src="https://img.shields.io/badge/CLI-Git%20Backed-2E3440" alt="CLI + Git" />
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
  </p>
</div>

## Why TacitContext

**Context belongs to the person, not to a single vendor, client, or code repository.**

When you work with AI over the long term across research, operations, writing, planning, and software development, vendor-cloud or client-private context tends to fail in two ways: it is an **opaque black box**—you cannot see what was quietly stored or rewritten, nor easily correct it—and it is **hard to take with you** when switching models, running multiple clients side by side, or moving to another device.

TacitContext separates personal context from any single tool and turns it into a local, human-readable, Git-versioned asset you own. Even if you use **only one client on one machine**, white-box control, zero background generative token cost, automatic transcript fallback, and benchmark-verified retrieval accuracy already make it a dependable long-term personal context layer; once you work across multiple general-purpose or developer agents and machines, the same context follows you naturally without re-explaining yourself.

## Design Highlights & What Sets It Apart

- **Built around the person, not a single repo or coding task**: Most rules and context tools are tied to one repository or coding session. TacitContext organizes context around you and all of your ongoing workstreams—research, planning, ops, writing, or software engineering—working equally well with general personal agents (such as Hermes) and developer clients.
- **Pure CLI + managed blocks, zero protocol glue**: No local MCP server inflating every turn with bulky tool schemas, and no brittle per-client Skill symlinks. Any agent that can run shell commands and read a context file integrates cleanly; a single persona supports `{machine,client|client}` scope expressions so each client sees only the rules that apply to it.
- **White-box dual Git repos + pluginized transcript capture**: Curated long-term context (`context/`: Persona, Workstreams, Pages) and automatically captured, redacted primary transcripts (`raw/`) live in two separate private Git repositories. Curated notes stay clean and directly editable in any text editor; transcript capture runs through a thin `stdin`/`stdout` plugin protocol (`clients[].capture`, with zero-dependency Python 3 reference plugins under `plugins/capture/` for Claude Code, Oh My Pi, and Antigravity) while the host enforces redaction, validation, and Git sync—so any client can be archived and searched down to exact line ranges.
- **Zero background generative LLMs, independent Pages/Raw search with `--fast` lexical mode**: No hidden background LLM ever summarizes or silently rewrites your context, incurring zero background chat token overhead. Pages (`tacit page search`) and Transcripts (`tacit raw search`) run on separate pipelines: Raw adds SQL metadata pre-filtering (`--machine`, `--client`, `--cwd`, `--since`, `--until`), a zero-model `--fast` FTS5 mode, and dated excerpts with temporal-preference decision scoring; `tacit raw show` renders clean Markdown dialogue with consecutive tool calls folded by default.
- **Single-process with no external database, ready for private networks**: Bundles an embedded SQLite FTS5 + zero-copy SIMD vector index (strictly a disposable cache) and syncs both repos over your own private Git remotes with automatic write replay on rebase conflicts. Accessible password-free on localhost and trusted private networks (LAN / Tailscale), backed by `tacit check` secret validation, pre-write secret blocking on workstreams, and automatic transcript redaction.
- **White-box paper-desk Web UI**: Turns your context folder into a readable desk—review sessions and recorded updates on a daily daylight ruler, browse evergreen pages and raw transcripts, probe model configs live in the browser, and toggle an optional native WebGL2 tactile paper-surface engine.

## Benchmarks

The repository includes a reproducible benchmark suite ([`benchmarks/TacitContext.Benchmarks`](docs/benchmarks.md)). All retrieval and abstention numbers below are measured on the production search pipeline (`qwen3-embedding-0.6b/Q8` + `jev-latest`, default `abstainThreshold = 0.85`):

| Dataset | Queries | Recall@5 | Hit@1 | All@5 | MRR | False Abstain | True Abstain |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| Built-in corpus (`own`) | 92 (73 pos / 19 neg) | **99.3%** | **100.0%** | 98.6% | **1.000** | **0.0%** | 89.5% |
| LongMemEval-S (full) | 487 (458 pos / 29 neg) | **83.2%** | **88.4%** | 74.7% | **0.893** | 9.4% | 65.5% |
| LoCoMo (full) | 1,982 (all pos, incl. 446 adversarial) | **86.1%** | 81.5% | 81.6% | **0.852** | 6.6% | — |

- **Near-zero underlying retrieval misses**: Across all 458 positive LongMemEval-S queries, only 2 returned results without the target (**0.4%**); single-session categories reach **90.2%–98.2%** Recall@5, while LoCoMo reaches **96.4%** on `single-hop` and **92.9%** on `temporal`.
- **Lightweight local engine**: On an Apple Silicon M6 Release build with `1024`-dim vectors (excluding external model inference), a 2,000-chunk index runs local FTS5 at **0.48 ms** P50, full-text + vector hybrid recall at **4.91 ms** P50, and incremental sync in **30.1 ms**.

See [`docs/benchmarks.md`](docs/benchmarks.md) for per-category breakdowns, threshold sweeps, and reproduction commands.

## How It Works

### Four Context Layers

| Layer | Storage | What it holds | How it enters context |
| :--- | :--- | :--- | :--- |
| **Persona** | `context/persona.md` | Hard rules (`Must`), preferences (`Defaults`), background (`About me`), tooling (`Capabilities`), and triggered `Domain` blocks | Filtered by current machine and client into the managed block; `Domain` blocks inject triggers only and load on demand via `tacit persona <domain>` |
| **Workstreams** | `context/workstreams/<slug>.md` | Ongoing efforts (`Background`, `Conventions`, `State`, rolling 4-line `Log`) with `active \| paused \| done` status | One-line summaries of `active` workstreams stay resident; full handoff and referenced page summaries load via `tacit ws show` |
| **Pages** | `context/pages/<slug>.md` | Flat evergreen Markdown handbook notes (`title`, `summary`, `updated`) with `[[slug]]` links; edited directly as files | Retrieved on demand via `tacit page search` / `tacit page list`, returning compact cards with relative paths and chunk line ranges |
| **Transcripts** | `raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl` | Redacted 4-role primary conversation archives captured via external plugins | Never injected; searched independently via `tacit raw search` (with SQL filters & `--fast` mode) and read as clean folded-tool Markdown via `tacit raw show` |

### Architecture Flow

```mermaid
flowchart LR
    Session["Agent Session"] <-->|Managed block| ClientContext["Client Context File"]
    Session -->|tacit page / raw / ws CLI| Service["TacitContext Local Service"]
    Session -->|"Native file edits (persona / pages)"| ContextRepo[("context/<br>Markdown + Git")]
    Service -->|"Workstream writes + watcher sync"| ContextRepo
    Clients["Client Session Logs"] -->|"Background capture + redaction"| Raw[("raw/<br>JSONL + Git")]
    ContextRepo & Raw -->|Incremental sync| Index[("cache/index.db<br>SQLite FTS5 + SIMD")]
    Index -->|"Independent Pages / Raw 17-way decision"| Service
    Service <-->|Private-network HTTP| Web["Paper-Desk Web UI"]
```

## Screenshots

<details>
<summary>Expand screenshots of the Paper-Desk Web UI (Today, Persona, Workstreams, Pages, Transcripts, Search, Appearance)</summary>

![Today — 18-week activity heatmap, daylight ruler, and daily chapters](docs/images/today.png)

| Persona & Domain Rules | Workstreams & Handoff Log |
| :---: | :---: |
| ![Persona](docs/images/memory-persona.png) | ![Workstreams](docs/images/memory-workstreams.png) |

| Curated Pages & Evolution | Captured Transcript Reader |
| :---: | :---: |
| ![Pages](docs/images/memory-pages.png) | ![Transcripts](docs/images/memory-raw.png) |

| Dual-Layer Hybrid Search | Tactile Paper Appearance (WebGL2) |
| :---: | :---: |
| ![Search](docs/images/memory-search.png) | ![Appearance](docs/images/settings-appearance.png) |

</details>

## Installation & Quick Start

Only **`git`** on `PATH` is required at runtime. Prebuilt archives are **self-contained binaries** (no .NET 11 runtime or Bun needed) covering `osx-arm64`, `win-x64`, `linux-x64`, and `linux-arm64`.

### Option 1: Let Your AI Agent Install & Configure It

If you already use an AI agent with shell access, send it this prompt:

```text
Please read https://github.com/kearril/tacit-context, install and initialize TacitContext on this machine, configure `tacit serve` to run in the background, and help me set up my clients, the two auxiliary models, and optional multi-machine Git sync. Ask me to confirm before choosing model endpoints or remote repository URLs.
```

### Option 2: Package Manager or Manual Install

**Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)**

```bash
brew install kearril/tap/tacit
# Upgrade (stop `tacit serve` first)
brew upgrade kearril/tap/tacit
```

**Scoop (Windows x64)**

```powershell
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
# Upgrade (stop `tacit serve` first)
scoop update tacit
```

<details>
<summary>Manual archive download / Build from source</summary>

**Manual download**: Grab the archive for your platform from [GitHub Releases](https://github.com/kearril/tacit-context/releases), verify its `.sha256` checksum (or `gh attestation verify <archive> --repo kearril/tacit-context`), extract into an empty directory, and add `tacit` to `PATH`:

```bash
mkdir -p <install-dir> && tar -xzf tacit-<version>-osx-arm64.tar.gz -C <install-dir>
ln -s <install-dir>/tacit ~/.local/bin/tacit
```

**Build from source** (requires .NET 11 SDK and Bun):

```bash
dotnet publish src/TacitContext.Cli -c Release -o <install-dir>
```

See [`docs/operations.md`](docs/operations.md) for self-contained trimmed packaging or skipping the Web UI build.

</details>

### Up and Running in 3 Steps

1. **Initialize the dual repositories and config**

   ```bash
   tacit init
   # Or clone existing private remotes on another device:
   # tacit init --context-remote <context-git-url> --raw-remote <raw-git-url>
   ```

2. **Start the local service**

   ```bash
   tacit serve
   ```

   Open `http://127.0.0.1:18888/` in your browser (also reachable directly from other devices on your LAN or private VPN such as Tailscale).

3. **Configure models and clients in the Web UI**

   Go to **Settings** (`/ui/settings`) to fill in your two auxiliary models (with inline connectivity probing before saving), add your clients from built-in presets or custom paths, and click **Restart** to apply.

### Auxiliary Models

TacitContext requires **two lightweight HTTP models** for search (no reranker needed). The service can start with models blank so you can fill them in via Web Settings (workstream writes and reads work immediately); once both are configured, retrieval is enabled, and temporary runtime outages degrade searches gracefully to full-text or unranked results.

| Model | Role | Protocols & Common References |
| :--- | :--- | :--- |
| **Embedding** | Generates vectors for Pages (with `title` + `summary` context) and Transcripts for semantic recall | **OpenAI Embeddings** (compatible with OpenAI, Ollama, `llama.cpp`, vLLM, Cloudflare Workers AI, etc.); common choices include `BGE-M3` (e.g. `@cf/baai/bge-m3`) and `Qwen3-Embedding` (e.g. `0.6B` / `4B`) |
| **Decision** | Single-shot probability multiple-choice scoring for search ranking, adaptive top-K filtering, and abstention (`17-way`, default `abstainThreshold = 0.85`), with no free-text generation | **System One** protocol and built-in `provider: cloudflare` adapter; common choices include TypeSafe `jev-latest` and Cloudflare `clef` / `clef-flash` (`@cf/cloudflare/clef`, `@cf/cloudflare/clef-flash`) |

> Any compatible local inference server or cloud API works. Keys can be stored in `config.yaml` (never echoed back by the settings API) or supplied via `TACIT_EMBEDDING_API_KEY` and `TACIT_DECISION_API_KEY`. The default abstention threshold is calibrated against `jev-latest`; when using another decision model, you can review `retrieval.abstainThreshold` in [`docs/configuration.md`](docs/configuration.md) or keep the default.

<details>
<summary>Common CLI commands, multi-machine sync & security boundary</summary>

Agents can run `tacit guide` anytime for the full writing manual, or `tacit <command> --help` for flags:

```bash
tacit page search "cache ttl jitter"         # Search curated pages (compact cards with line ranges)
tacit page list --limit 20                   # List pages by updated date with line counts and summaries
tacit raw search "sqlite lock" --cwd my-app --since 7d  # Filtered raw search (or add --fast for zero-model FTS5)
tacit raw show <id>#L40-52                              # Read clean Markdown dialogue with folded tools (--tools expands)
tacit ws show <name>                                    # Read a workstream handoff and referenced page summaries
tacit persona <domain> --client claude                  # Load on-demand domain rules
tacit raw list --cwd my-app --limit 10                  # Inspect recently active captured transcripts
tacit raw scan --force && tacit sync                    # Capture active sessions & sync before switching devices
tacit raw clear --client claude --yes                   # Clear this machine's archives/watermarks for one client
tacit check                                  # Validate config, persona, workstreams, pages, links, and secrets
tacit status                                 # Check version, paths, repos, models, index coverage, and clients
tacit restart                                # Reload config.yaml in place and wait for apply or rollback
```

**Multi-machine Git sync**: Point `context/` and `raw/` at two empty private Git remotes. The service pulls every 5 minutes by default, auto-replays unpushed service writes on rebase conflicts (preserving old commits under `refs/tacit/replayed`), and pauses safely only when hand-edited files conflict. See [`docs/operations.md`](docs/operations.md).

**Private-network security boundary**: Listens on `0.0.0.0:<port>` with no login password, allowing strictly loopback and private-network peers (`127/8`, `10/8`, `172.16/12`, `192.168/16`, `100.64/10`, `fc00::/7`, `fe80::/10`) based on direct socket peer addresses (never `X-Forwarded-For`—do not place behind a reverse proxy or public load balancer). Enforces same-origin `Origin`, `Host` DNS-rebinding checks, and `Content-Type: application/json` on writes; blocks suspected secrets before writing and automatically redacts credentials during transcript capture.

</details>

## Upgrading from v1

v2 is a major architectural release (pure CLI + managed blocks, dual Git repositories, two auxiliary models, removing MCP and built-in Skills). Follow [`docs/migration-v2.md`](docs/migration-v2.md) for the one-time migration and `tacit check` verification.

## Documentation

> Note: Detailed reference docs under `docs/` are written in Simplified Chinese; `tacit --help`, `tacit guide`, and `/api/openapi.json` are in English.

- [`docs/design.md`](docs/design.md) — Four-layer context, independent Pages/Raw retrieval, native file editing, Web UI, and security boundaries
- [`docs/decisions.md`](docs/decisions.md) — Current architectural decisions, rationale, and rejected alternatives
- [`docs/configuration.md`](docs/configuration.md) — `TACIT_HOME`, environment variables, `config.yaml` validation, and Web Settings scope
- [`docs/context-files.md`](docs/context-files.md) — `context/` Markdown and `raw/` JSONL file formats
- [`docs/operations.md`](docs/operations.md) — Data layout, dual-repo Git sync, transcript capture, background services, troubleshooting, and packaging
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Capture Plugin Protocol v1 specification, official reference plugins (`plugins/capture/`), and debugging
- [`docs/development.md`](docs/development.md) — Codebase map, testing seams, capture plugin conventions, Web conventions, and glossary
- [`docs/benchmarks.md`](docs/benchmarks.md) — Retrieval regression and local index performance benchmark guide and baselines
- [`docs/migration-v2.md`](docs/migration-v2.md) — v1 → v2 manual migration guide and `tacit check` verification
- [`CHANGELOG.md`](CHANGELOG.md) — Bilingual release notes and version history

## License & Feedback

Released under the [Apache License 2.0](LICENSE). Third-party notices bundled in release archives are listed in `THIRD-PARTY-NOTICES.txt`. Questions, suggestions, and bug reports are welcome via [GitHub Issues](https://github.com/kearril/tacit-context/issues).
