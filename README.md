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

Most memory hooks inject speculative snippets after every user message or run hidden LLMs to rewrite summaries in the background—adding noise to the conversation and turning your long-term personal context into a black box.

TacitContext stays silent by default. A thin static managed block keeps only your core habits, domain triggers, and active workstream summaries in your user-level instruction files (such as `AGENTS.md` / `CLAUDE.md`), leaving every prompt clean. Whenever an agent actually needs domain guidance, workstream state, evergreen notes, or a past conversation, it pulls exactly what it needs through the `tacit` CLI. Any agent client capable of reading/writing files and running shell commands works out of the box, with per-machine and per-client filtering for global rule projection.

Everything lives locally as plain Markdown (`context/`) and redacted JSONL (`raw/`) in two private Git repositories you own, served by a single private-network process with a light/dark Web console (`http://127.0.0.1:18888` locally by default).

<details>
<summary>Screenshots (light / dark)</summary>

| | Light | Dark |
| :---: | :---: | :---: |
| **Overview** | ![Overview — light theme](docs/images/screenshots/overview-light.png) | ![Overview — dark theme](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — light theme](docs/images/screenshots/pages-light.png) | ![Pages — dark theme](docs/images/screenshots/pages-dark.png) |

</details>

## How You and Your Agent Work Together

TacitContext is a **semi-automated, human-agent co-governed** context layer: capture, indexing, and sync run automatically in the background, while you and your primary agents collaborate on rule maintenance, knowledge preservation, and on-demand retrieval across four context layers. In everyday use you do not need to memorize commands—just tell your agent in natural language what you need, and it decides which layer to read from and where to write new conclusions:

- **Persona** — *Who you are and how to work with you*
  Holds your durable boundaries, working habits, machine environment, and rules for specific situations. At the start of each new conversation, the core subset is loaded automatically through the managed block; when a task enters a specific domain, the agent loads the detailed rules on demand. **Changes to these rules require your explicit approval**; agents never rewrite them silently.
- **Workstreams** — *What you are working on*
  Records the background, conventions, latest progress, and handoff log of ongoing initiatives. Once you ask your agent to create a workstream for something, any new session—on another tool or device—can read it and pick up where you left off; update it at milestones and archive it when done.
- **Pages** — *Conclusions worth keeping long-term*
  A personal knowledge base co-authored with your agents, where technical decisions, debugging lessons, research notes, project references, and anything else worth keeping across sessions can be written. Agents save useful conclusions as they work and search Pages first when related topics come up; outdated pages are updated in place or deleted.
- **Transcripts (archived under `raw/`)** — *A safety net for everything you have said*
  Capture plugins redact and archive raw conversations from each client and device in the background as a safety net. Even if something was not summarized into Pages at the time, you can ask your agent to search past conversations later.

Collaboration usually works like this: you say "pick up the deployment issue from last time" in any client, and your primary agent first reads the active workstream index in the managed block, then fetches the corresponding handoff state. After the issue is solved, you tell it to "save what we concluded this time"; it writes the result to `pages/` and updates the workstream if needed. If you want every client to follow a new rule from now on, it asks for your approval before editing `persona.md`.

This collaboration does not depend on any particular client or model: the managed block lives in each client's own instruction file, reads and writes go through the `tacit` CLI and plain file operations, and rules, workstreams, and knowledge are stored as Markdown in your own Git repositories. Whichever agent client or model provider you switch to, your long-term context follows you unchanged and is never locked into a single client or model vendor.

> **Who it's for**: People who care about clean context windows and want **transparent co-governance** with their agents—treating personal rules and knowledge like plain-text notes or code. If you prefer a hands-off, fully automated background memory daemon, that is a different design trade-off.

## Quick Start

Prebuilt releases are self-contained binaries (`osx-arm64`, `win-x64`, `linux-x64`, `linux-arm64`); the core service needs only `git` on `PATH` at runtime. Multi-machine sync, running in the background as a service, and the full configuration reference are in [`docs/operations.md`](docs/operations.md).

> **Prefer to let an AI Agent do it?** Send it this prompt:

```text
Please read the README at https://github.com/kearril/tacit-context and the documents it references, then deploy TacitContext on this machine and configure `tacit serve` to run in the background. Ask me to confirm before writing model endpoints, remote URLs, or client configuration.
```

1. **Install**: Install `tacit` with a package manager, or download the archive for your architecture from [Releases](https://github.com/kearril/tacit-context/releases):

   ```bash
   # Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
   brew install kearril/tap/tacit

   # Scoop (Windows x64)
   scoop bucket add kearril https://github.com/kearril/scoop-bucket
   scoop install tacit
   ```

  Prebuilt packages and archives do not include capture plugins. Capture is driven entirely by external plugins: each plugin decides its own data sources, filtering rules, and capture granularity, so when a client's log format changes you can update your local plugin without waiting for a TacitContext release. The repository ships three reference scripts the author uses daily (`claude.py`, `omp.py`, `antigravity.py`, for Claude Code, Oh My Pi, and Antigravity CLI), ready to copy into `~/.tacit/plugins/` or adapt as needed; for Desktop apps or other clients, write your own plugin per [`docs/capture-plugins.md`](docs/capture-plugins.md). **Recommended for your regular clients**: once a client's `capture` command is set in `config.yaml` or the Web Settings page, the service collects automatically and redacts before archiving to `raw/`; you can browse the Web Raw page without configuring auxiliary models.

2. **Initialize and Start**: Initialize the dual repositories, then start the service:

   ```bash
   tacit init
   tacit serve
   ```

3. **Open and Configure**: Open `http://127.0.0.1:18888/` in a local browser (the service accepts loopback and private-network sources only). In the Settings page, add each client (with its own `contextFile`) and the two auxiliary models (with live probing), or edit `~/.tacit/config.yaml` directly (fields and examples in [`docs/operations.md`](docs/operations.md)). The service still starts without models; full retrieval is just unavailable.

   Open each client's `contextFile` and confirm a `<!-- tacit:begin ... -->` managed block has appeared to finish deployment. Optional checks: `tacit check` validates config and the `context/` repository, and `tacit probe` sends live requests to the configured model endpoints. Agents can run `tacit guide` anytime for the writing manual, or `tacit --help` for all commands.

## Benchmarks

Measured on the production search pipeline (`harrier-oss-v1-0.6b` + `jev-latest`, `abstainThreshold = 0.85`):

| Dataset | Queries | Recall@5 | Hit@1 | MRR |
| :--- | :--- | ---: | ---: | ---: |
| Built-in corpus (`own`) | 92 (73 pos / 19 neg) | **100.0%** | **100.0%** | **1.000** |
| LongMemEval-S | 487 (458 pos / 29 neg) | **90.1%** | **92.6%** | **0.935** |
| LoCoMo | 1,982 (all positive) | **86.6%** | **78.8%** | **0.839** |

On a 2,000-chunk, 1024-dim local index in an Apple Silicon reference environment, FTS5 runs at **0.44 ms** P50, hybrid recall at **4.44 ms** P50, and the end-to-end local search pipeline at **4.48 ms** P50. These numbers reflect **single-shot static retrieval**; in real workflows, your primary agent can follow up across multiple tool calls, traverse `[[slug]]` links, or run `tacit raw search --fast` for exact lexical lookups. Full category breakdowns, threshold sweeps, and reproduction steps are in [`docs/benchmarks.md`](docs/benchmarks.md).

## Documentation

> Detailed docs under `docs/` are written in Simplified Chinese; `tacit --help`, `tacit guide`, and `/api/openapi.json` are in English.

- [`docs/design.md`](docs/design.md) — Core system design: four-layer model, independent Pages/Raw retrieval, managed blocks, dual-repo sync, and security boundaries
- [`docs/operations.md`](docs/operations.md) — Data layout, file formats, environment variables, `config.yaml` reference, multi-machine sync, maintenance, troubleshooting, and packaging
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Language-agnostic Capture Plugin Protocol v1.1 specification (`stdin` JSON / `stdout` NDJSON) and zero-third-party-dependency Python 3 reference plugins
- [`docs/development.md`](docs/development.md) — Assembly boundaries, plugin and Web conventions, and testing seams
- [`docs/benchmarks.md`](docs/benchmarks.md) — Retrieval and local index performance baselines and reproduction
- [`CHANGELOG.md`](CHANGELOG.md) — Bilingual release notes and version history

## License & Feedback

Released under the [Apache License 2.0](LICENSE). Questions and bug reports are welcome via [GitHub Issues](https://github.com/kearril/tacit-context/issues).
