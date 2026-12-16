<div align="center">
  <img src="docs/images/logo.png" width="88" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>A quiet layer of tacit context shared across your AI agents—out of the way until it matters.</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Bun-Web_UI-14151a?logo=bun&logoColor=fbf0df" alt="Bun" />
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
  </p>
</div>

> **Quiet in the background. Precise on demand. Yours across every agent and device.**

Most memory hooks inject speculative snippets after every user message or run hidden LLMs to rewrite summaries in the background—adding noise to the conversation and turning your context into a black box.

TacitContext stays silent by default. A thin static managed block keeps only your core rules, domain triggers, and active workstream summaries in view, leaving every prompt clean. Whenever an agent actually needs domain guidance, workstream state, evergreen notes, or a past conversation from another client or machine, it pulls exactly what it needs through the `tacit` CLI—with local hybrid search and probability-gated abstention, and zero background generative LLM overhead.

Everything lives locally as plain Markdown (`context/`) and redacted JSONL (`raw/`) in two private Git repositories you own, served by a single private-network process with an embedded SQLite FTS5 + SIMD vector index and a lightweight light/dark Web console.

<details>
<summary>Screenshots (light / dark)</summary>

| | Light | Dark |
| :---: | :---: | :---: |
| **Overview** | ![Overview — light theme](docs/images/screenshots/overview-light.png) | ![Overview — dark theme](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — light theme](docs/images/screenshots/pages-light.png) | ![Pages — dark theme](docs/images/screenshots/pages-dark.png) |

</details>

## How It Works Day-to-Day

TacitContext is a lightweight context layer **co-governed by you and your primary agents**—**you set the rules and review long-term boundaries, your agents curate notes and pull details on demand, and capture plugins archive raw transcripts as a safety net**:

- **Silent at session start**: Each client shares core rules, domain triggers, and active workstream summaries through a thin static managed block—no repeated introductions and no speculative per-turn injection.
- **Pulled on demand**: When a task enters a specific domain, continues a cross-device workstream, or needs a past debugging trace, the agent calls the `tacit` CLI to fetch the exact domain rules, evergreen page (`context/`), or archived transcript (`raw/`).
- **Curated with you, not guessed in the background**: At milestones or after solving a problem, the agent writes lasting notes to `pages/` or updates the active workstream; durable preference changes go into `persona.md` only after you agree.
- **Captured as a safety net, trimmed occasionally**: Capture plugins quietly redact and archive client transcripts into `raw/` so nothing is lost even when you forget to take notes; every now and then, archive finished workstreams or prune stale pages in the Web console or chat to keep the context crisp.

> **Who it's for**: People who care about clean context windows and want transparent co-ownership over their rules and notes alongside their agents—treating personal context like plain-text notes or code. If you prefer a hands-off, fully automated background memory daemon, that is a different design trade-off.

## Quick Start

Prebuilt releases are self-contained binaries (`osx-arm64`, `win-x64`, `linux-x64`, `linux-arm64`) and require only `git` on `PATH`.

### Option 1: Let Your AI Agent Set It Up

```text
Please read https://github.com/kearril/tacit-context, install and initialize TacitContext on this machine, configure `tacit serve` to run in the background, and help me set up my clients, the two auxiliary models, and optional multi-machine Git sync. Ask me to confirm before choosing model endpoints or remote repository URLs.
```

### Option 2: Package Manager

```bash
# Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
brew install kearril/tap/tacit

# Scoop (Windows x64)
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

> Manual archive download, checksum/attestation verification, and building from source are covered in [`docs/operations.md`](docs/operations.md).

### Run in 3 Steps

```bash
tacit init     # Initialize dual repos and config (pass --context-remote / --raw-remote on additional devices)
tacit serve    # Start the local service, then open http://127.0.0.1:18888/
```

Once the service is running, the Web UI is served at `http://127.0.0.1:18888` by default (configurable in `config.yaml`). Open **Settings** (`http://127.0.0.1:18888/ui/settings`) to configure the two lightweight auxiliary models (with live probing), add your clients, and click **Restart**:
- **Embedding**: OpenAI Embeddings API for semantic recall (e.g. `harrier-oss-v1-0.6b`, `Qwen3-Embedding`, `BGE-M3`).
- **Decision**: System One protocol or `provider: cloudflare` for single-shot ranking and abstention (e.g. `jev-latest`, `clef`).

Agents can run `tacit guide` anytime for the full writing manual, or `tacit --help` for commands.

## Benchmarks

Measured on the production search pipeline (`harrier-oss-v1-0.6b` + `jev-latest`, `abstainThreshold = 0.85`):

| Dataset | Queries | Recall@5 | Hit@1 | MRR |
| :--- | :--- | ---: | ---: | ---: |
| Built-in corpus (`own`) | 92 (73 pos / 19 neg) | **100.0%** | **100.0%** | **1.000** |
| LongMemEval-S | 487 (458 pos / 29 neg) | **90.1%** | **92.6%** | **0.935** |
| LoCoMo | 1,982 | **86.6%** | **78.8%** | **0.839** |

On a 2,000-chunk, 1024-dim local index, FTS5 runs at **0.44 ms** P50, hybrid recall at **4.44 ms** P50, and the end-to-end local search pipeline at **4.48 ms** P50. These numbers reflect **single-shot static retrieval**; in real workflows, your primary agent can follow up across multiple tool calls, traverse `[[slug]]` links, or run `tacit raw search --fast` for exact lexical lookups. Full category breakdowns, threshold sweeps, and reproduction steps are in [`docs/benchmarks.md`](docs/benchmarks.md).

## Documentation

> Detailed docs under `docs/` are written in Simplified Chinese; `tacit --help`, `tacit guide`, and `/api/openapi.json` are in English.

- [`docs/design.md`](docs/design.md) — Core system design: four-layer model, independent Pages/Raw retrieval, managed blocks, dual-repo sync, and security boundaries
- [`docs/operations.md`](docs/operations.md) — Data layout, file formats, environment variables, `config.yaml` reference, multi-machine sync, maintenance, troubleshooting, and packaging
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Language-agnostic Capture Plugin Protocol v1.1 specification (`stdin` JSON / `stdout` NDJSON) and zero-dependency Python 3 reference plugins
- [`docs/development.md`](docs/development.md) — Assembly boundaries, plugin and Web conventions, and testing seams
- [`docs/benchmarks.md`](docs/benchmarks.md) — Retrieval and local index performance baselines and reproduction
- [`CHANGELOG.md`](CHANGELOG.md) — Bilingual release notes and version history

## License & Feedback

Released under the [Apache License 2.0](LICENSE). Questions and bug reports are welcome via [GitHub Issues](https://github.com/kearril/tacit-context/issues).
