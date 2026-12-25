<div align="center">
  <img src="docs/images/logo.png" width="84" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>面向个人的跨客户端 AI 上下文层（Personal Context）——纯 Markdown + 私有 Git，默认静默，由 Agent 通过 CLI 按需检索。</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <a href="README.md">English</a> · <strong>简体中文</strong>
  </p>
</div>

| | 浅色 | 深色 |
| :---: | :---: | :---: |
| **概览** | ![概览 — 浅色主题](docs/images/screenshots/overview-light.png) | ![概览 — 深色主题](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — 浅色主题](docs/images/screenshots/pages-light.png) | ![Pages — 深色主题](docs/images/screenshots/pages-dark.png) |

## 为什么是 TacitContext

与其用脆弱的后台摘要管道替你猜“该记住什么”，不如让长期上下文回归**纯文本 Markdown + Git**——随着主力模型越来越强，把判断权交回给按需检索和精读的主力 Agent，记忆资产也能脱离模型与客户端演进长期有效。

TacitContext 把你的长期上下文抽离为**归属个人、白盒可读、按需触发**的本地双私有 Git 仓库（`context/` 存提炼后的规则、主线与知识页，`raw/` 存脱敏原始对话）：

| 维度 | 客户端自带自动记忆 | 自动记忆插件 / 记忆服务 | 手写 `CLAUDE.md` + 笔记 | **TacitContext** |
| :--- | :--- | :--- | :--- | :--- |
| **跨端与防锁死** | 锁死在单一客户端 | 依赖特定协议或常驻服务 | 需人肉跨端复制同步 | **独立私有 Git 仓，按机器/客户端自动投影，随时无缝换工具** |
| **上下文洁净度** | 每轮易塞入猜测片段 | 依赖每轮 Hook 注入，易带噪音 | 越写越长，挤占常驻窗口 | **仅常驻极薄托管区块，其余按需经 `tacit` CLI 精准检索** |
| **可控与透明度** | 黑盒写入，难查改 | 后台 LLM 改写，耗 Token 且难审 | 纯文本可读，缺结构校验 | **纯 Markdown + Git 历史；`persona.md` 须同意才改，零后台 LLM 改写** |
| **历史对话兜底** | 依赖厂商摘要，易丢细节 | 依赖后台抽取，原话难回溯 | 无自动归档与跨端查词 | **插件后台脱敏归档 `raw/`，支持语义检索与零模型词法查词** |

> **适用人群与边界**：适合希望**随时无缝切换 AI 客户端与模型、不被单一厂商锁死**，同时重视上下文洁净度、偏好与 Agent **透明共治**长期规则与知识的个人开发者。项目定位于单人本机/受信任私网使用，不面向多用户服务端记忆后端，也与零干预的全自动后台记忆取向不同。

## 快速开始

预编译发行包为自包含单进程二进制（`osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`），核心服务运行期只需 `PATH` 中有 `git`；多机同步、后台常驻与完整参数见 [`docs/operations.md`](docs/operations.md)。

> **也可以直接让 AI Agent 代劳部署**，把下面这段发给它：

```text
请阅读 https://github.com/kearril/tacit-context 的 README 及其中提到的文档，在本机部署 TacitContext 并配置 `tacit serve` 后台常驻；写入模型端点、远端地址或客户端配置前先与我确认。
```

### 1. 安装

用包管理器安装 `tacit`，或从 [Releases](https://github.com/kearril/tacit-context/releases) 下载对应架构压缩包：

```bash
# Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
brew install kearril/tap/tacit

# Scoop (Windows x64)
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

### 2. 初始化并启动服务

```bash
tacit init
tacit serve
```

### 3. 配置客户端并验证

1. 浏览器打开本机控制台 `http://127.0.0.1:18888/`（仅放行回环与私网来源），在设置页添加各客户端（各自独立 `contextFile`，如 `~/.claude/CLAUDE.md`），并按需填入 **embedding 模型**（OpenAI Embeddings 兼容接口）与 **decision 模型**（TypeSafe System One 协议或 Cloudflare `clef`）后点击探活；也可以直接编辑 `~/.tacit/config.yaml`（参数见 [`docs/operations.md`](docs/operations.md)）。未配齐模型时服务照常启动，规则投影、主线读写与 `tacit raw find` 立即可用。
2. 打开各客户端的 `contextFile`，看到 `<!-- tacit:begin ... -->` 托管区块即接入完成。

```bash
tacit status   # 查看服务状态、双仓同步、客户端注入与向量覆盖率
tacit check    # 离线校验配置、Markdown 结构、[[slug]] 死链与凭据泄露
tacit probe    # 实测已配置的嵌入与决策模型端点
```

<details>
<summary>可选：启用原始对话自动采集插件（推荐）</summary>

预编译包与包管理器默认不含采集插件。原始对话采集由外部插件驱动（语言无关，[`docs/capture-plugins.md`](docs/capture-plugins.md)），客户端日志格式变动时只需改本地插件，无需等待主程序发版。

仓库在 [`plugins/capture/`](plugins/capture/) 附带三份零第三方依赖的 Python 3 参考脚本（`claude.py`、`omp.py`、`antigravity.py`，对应 Claude Code、Oh My Pi、Antigravity CLI）：从仓库下载所需脚本放到 `~/.tacit/plugins/`，在 `config.yaml` 或 Web 设置页填入对应 `capture` 命令即可自动脱敏归档到 `raw/`，无需配齐辅助模型即可在 Web 控制台浏览或用 `tacit raw find` 检索。

</details>

## 如何工作

<p align="center">
  <img src="docs/images/workflow.svg" width="100%" alt="TacitContext 工作流架构：多客户端仅读取极薄静态托管区块，按需经 tacit CLI 与本地单进程服务检索 context/ 与 raw/ 两个私有 Git 仓库" />
</p>

采集、索引、托管区块刷新与双仓 Git 同步在后台自动完成；规则维护、主线交接与知识沉淀由你和主力 Agent 围绕**四层上下文**人机共治（日常只需用自然语言沟通，不必背命令）：

- **Persona（个人规则）** — 存放在 `context/persona.md`。记录长期红线、工作偏好、设备能力和按场景触发的领域规则；按当前机器与客户端过滤后，仅将核心规则和领域触发器投影到托管区块，详细领域规则按需经 `tacit persona <domain>` 加载。**修改 `persona.md` 必须先经过你明确同意。**
- **Workstreams（工作主线）** — 存放在 `context/workstreams/<slug>.md`。记录进行中事务的背景、约定、当前状态与滚动交接日志；活跃主线的一行摘要常驻托管区块，换工具或换设备后经 `tacit ws show <name>` 立刻接上进度。
- **Pages（知识沉淀）** — 存放在 `context/pages/<slug>.md`。个人常青知识库（技术决策、排错经验、调研笔记等），支持 `[[slug]]` 互链。默认不注入对话，按需经独立 Pages 管道检索与精读。
- **Transcripts（原始对话）** — 存放在独立私有仓 `raw/`（脱敏 JSONL）。外部采集插件在后台自动归档各端原始对话，落盘前由宿主强制脱敏凭据；**永不自动注入对话**，仅作兜底回查。

> **延伸用法（网页对话 / 云端只读共享）**：由于 `context/` 是独立于 `raw/`、体积精炼且经 `tacit check` 凭据校验的纯 Markdown 私有 Git 仓库，除了本地 CLI 客户端外，你也可以直接将其远端私有仓连接到支持读取 GitHub 私有仓库的网页对话或移动端 AI 客户端（如 Claude、ChatGPT、Gemini、Grok Bot、Muse 等），作为只读高层背景跨生态共享（仅接入 `context/`、勿接入 `raw/`；日常修改与写回仍保留在本地客户端与 Git 工作流中）。

### 实际效果一览

**客户端指令文件里的托管区块**（仅常驻极薄索引与规则，区块外手写内容字节级保留）：

```markdown
<!-- tacit:begin managed by TacitContext; do not edit here -->
Machine: dev-box — Primary workstation

## Must
- 修改数据库表结构前先给出可执行的回滚方案。

## Domains
When one applies, run `tacit persona <domain> --client claude` and follow its rules.
- db-migration: 编写数据迁移脚本或调整线上索引时

## Workstreams
When the work enters one, run `tacit ws show <name>` first.
- query-latency: 将事件表 P99 查询延迟压回 100ms 以内

## Context
- ...
<!-- tacit:end -->
```

**Agent 按需检索知识页或回查原始对话**（精简卡片直接给出精确行号与关联页）：

```text
$ tacit page search "PostgreSQL 连接池耗尽"
1. pages/postgres-slow-query.md#L5-18  (2026-10-06)  PostgreSQL 连接池耗尽与慢查询积压
   Summary: 早高峰期间接口 P99 延迟从 40ms 飙升到 8.5s，应用日志大量抛出 NpgsqlException...
   Match: 开启 pg_stat_statements 按 total_exec_time 倒序排查，发现 event_logs 表已有 1200 万行...
   Links: pages/cloud-snapshot-backup.md, pages/incremental-watermark.md

$ tacit raw find "statement_timeout" --since 30d
1. raw:a1b2c3d4#L28-41  (2026-10-06 · dev-box/claude · api-service)  排查早高峰连接池超时
   Match: user: 接口从 9 点开始大量报 connection pool exhausted ... [3 tools] ... assistant: 给应用账号设 statement_timeout = '15s' 切断失控长查询。
```

## 基准表现

TacitContext **零后台大模型改写**，单次语义检索仅依靠本地嵌入式引擎（SQLite FTS5 + 内存 SIMD 向量）与一次概率门控（Pages 至多 16 条候选、Raw 至多 24 槽受控多块候选，单次择优或整体弃答）完成。以下为生产检索管线在**单轮静态裸搜**口径下的实测基线（本地 `0.6B` 嵌入模型 `microsoft/harrier-oss-v1-0.6b` + 决策模型 TypeSafe `jev-latest`，`abstainThreshold = 0.85`）：

- **高信噪比、不塞假线索**：LongMemEval-S 全量 458 道正例中，返回结果但不含目标的**漏检数为 0（0.0%）**——只要未弃答即 100% 命中目标会话，首条命中率 `95.6%`、多目标全中 `All@5` 达 `90.0%`（仅 `2.6%` 保守弃答）。
- **编码长对话块级精准定位**：在涵盖多话题漂移、3,000+ 字长回复与前文浅提后文推翻的 `coding-raw` 长对话集上，会话命中率 `100.0%`、块级 `ChunkHit@1` 达 `87.0%`，零模型 `raw find` 命中率 `100.0%`。
- **毫秒级本地引擎**：Apple Silicon 参考环境、2,000 切块（1024 维向量）下，FTS5 P50 `0.34 ms`，混合召回 P50 `4.64 ms`，端到端本地管线 P50 `4.68 ms`。

| 数据集 | 规模 | Recall@5 | Hit@1 | All@5 | MRR | 正例误拒 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| 内置双管道语料（`own`） | 92 题（73 正 / 19 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| 编码长对话（`coding-raw`） | 28 题（23 正 / 5 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S（纯 Raw 长对话） | 487 题（458 正 / 29 负） | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo（纯 Raw 超长对话） | 1,982 题（全正例） | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

以上为单轮无过滤静态检索下限；实际使用中主力 Agent 可结合元数据预过滤（`--since` / `--cwd` / `--client`）、沿 `[[slug]]` 跳链或 `tacit raw find` 词法查词多轮补全。完整类别拆解、阈值扫描与复现步骤见 [`docs/benchmarks.md`](docs/benchmarks.md)。

## 文档导航

- [`docs/design.md`](docs/design.md) — 系统核心设计：四层模型、独立双管道检索、托管区块投影、双仓同步与安全边界
- [`docs/operations.md`](docs/operations.md) — 数据布局、文件格式速查、`config.yaml` 参数表、多机同步、维护、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — 语言无关的原始对话采集插件协议（v1.1）与零第三方依赖 Python 3 参考插件
- [`docs/development.md`](docs/development.md) — 程序集边界、插件与前端工程约定、测试接缝
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索召回与本地性能基准基线及复现方法
- [`CHANGELOG.zh-CN.md`](CHANGELOG.zh-CN.md) — 版本更新日志（[English](CHANGELOG.md)）

## 许可与反馈

采用 [Apache License 2.0](LICENSE) 发布；问题与建议欢迎提交至 [GitHub Issues](https://github.com/kearril/tacit-context/issues)。
