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

TacitContext is a **semi-automated, human-agent co-governed** context layer: capture, sync, and retrieval run automatically in the background, while you and your primary agents maintain the rules and knowledge across four context layers. In everyday use you do not need to memorize commands—just tell your agent in natural language what you need, and it decides which layer to read from and where to write new conclusions:

- **Persona** — *Who you are and how to work with you*
  Holds your durable boundaries, working habits, machine environment, and rules for specific situations. At the start of each new conversation, the core subset is loaded automatically through the managed block; when a task enters a specific domain, the agent loads the detailed rules on demand. **Changes to these rules require your explicit approval**; agents never rewrite them silently.
- **Workstreams** — *What you are working on*
  Records the background, conventions, latest progress, and handoff log of ongoing initiatives. Once you ask your agent to create a workstream for something, any new session—on another tool or device—can read it and pick up where you left off; update it at milestones and archive it when done.
- **Pages** — *Conclusions worth keeping long-term*
  A personal knowledge base co-authored with your agents, where technical decisions, debugging lessons, research notes, project references, and anything else worth keeping across sessions can be written. Agents save useful conclusions as they work and search Pages first when related topics come up; outdated pages are updated in place or deleted.
- **Transcripts (archived under `raw/`)** — *A safety net for everything you have said*
  Capture plugins redact and archive raw conversations from each client and device in the background as a safety net. Even if something was not summarized into Pages at the time, you can ask your agent to search past conversations later.

Collaboration usually works like this: you say "pick up the deployment issue from last time" in any client, and your primary agent first reads the active workstream index in the managed block, then fetches the corresponding handoff state. After the issue is solved, you tell it to "save what we concluded this time"; it writes the result to `pages/` and updates the workstream if needed. If you want every client to follow a new rule from now on, it asks for your approval before editing `persona.md`.

> **Who it's for**: People who care about clean context windows and want **transparent co-governance** with their agents—treating personal rules and knowledge like plain-text notes or code. If you prefer a hands-off, fully automated background memory daemon, that is a different design trade-off.

## Quick Start

Prebuilt releases are self-contained binaries (`osx-arm64`, `win-x64`, `linux-x64`, `linux-arm64`). Single-machine deployment takes the four steps below; multi-machine sync, running as a system service, and the full configuration reference are in [`docs/operations.md`](docs/operations.md).

> **Prefer to let an AI Agent do it?** Send it the prompt below and it will follow the same four steps.

```text
Please read the README, docs/design.md, docs/operations.md, and docs/capture-plugins.md at https://github.com/kearril/tacit-context, and deploy TacitContext on this machine following the four steps (Install -> Configure -> Verify -> Start), including running `tacit serve` in the background. Ask me to confirm auxiliary model endpoints, multi-machine Git remote URLs, and the list of clients before writing config. Afterward, run the verification checks, confirm managed blocks appear in each client's context file, and report the results.
```

1. **Install**: Install the `tacit` binary; the binary itself needs only `git` on `PATH` at runtime:

   ```bash
   # Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
   brew install kearril/tap/tacit

   # Scoop (Windows x64)
   scoop bucket add kearril https://github.com/kearril/scoop-bucket
   scoop install tacit
   ```

   Prebuilt packages and archives do not include capture plugins. To automatically archive conversations from your clients, download the matching script from [`plugins/capture/`](plugins/capture/) into `~/.tacit/plugins/`; the built-in reference plugins target the CLI versions of their clients (`claude.py`, `omp.py`, `antigravity.py`, requiring `python3`). For Desktop apps or other clients, write or adapt a plugin per [`docs/capture-plugins.md`](docs/capture-plugins.md); manual downloads and building from source are covered in [`docs/operations.md`](docs/operations.md).

2. **Configure**: Run `tacit init` to initialize the dual repositories and config skeleton (pass `--context-remote` / `--raw-remote` for multi-machine setups; complete the first `tacit sync` push on the primary machine before adding other machines):

   ```bash
   tacit init
   ```

   Edit `~/.tacit/config.yaml` to give each client its own unique global `contextFile`, configure its `capture` plugin, and fill in the two auxiliary models (full field reference in [`docs/operations.md`](docs/operations.md)):

   - **Embedding**: Full OpenAI Embeddings endpoint URL (e.g. `https://embedding.example.com/v1/embeddings`, not just the base host) for semantic recall (e.g. `harrier-oss-v1-0.6b`, `Qwen3-Embedding`, `BGE-M3`).
   - **Decision**: System One protocol or `provider: cloudflare` for single-shot ranking and abstention (e.g. `jev-latest`, `clef`).

   Alternatively, leave models and clients empty for now and fill them in from the Web Settings page (`http://127.0.0.1:18888/ui/settings`) after Step 4; the page includes live model probing, and the service still starts without models—full retrieval is just unavailable.

3. **Verify (Before Starting)**: None of these commands require the service to be running:

   ```bash
   tacit check   # Offline validation of config.yaml, repository format, [[slug]] links, and high-confidence secrets
   tacit probe   # Sends live requests to the configured model endpoints to verify connectivity and response format
   ```

4. **Start & Verify**: Run `tacit serve`, then confirm the service and client managed blocks are ready:

   ```bash
   tacit serve
   # In another terminal:
   tacit status
   tacit raw scan --dry-run
   ```

   Open `http://127.0.0.1:18888/` locally to enter the Web console (the service accepts loopback and private-network sources only); `tacit status` lists dual-repo sync, model configuration, managed-block injection, and capture status for each client. Open each client's `contextFile` and confirm a `<!-- tacit:begin ... -->` managed block has appeared to finish deployment. Agents can run `tacit guide` anytime for the writing manual, or `tacit --help` for all commands.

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
