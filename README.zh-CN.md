<div align="center">
  <img src="docs/images/logo.png" width="88" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>为你与所有 AI Agent 建立静默的个人上下文默契——藏在幕后，按需即达。</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Bun-Web_UI-14151a?logo=bun&logoColor=fbf0df" alt="Bun" />
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <a href="README.md">English</a> · <strong>简体中文</strong>
  </p>
</div>

> **平时静默在幕后，需要时精准即达，跟着人跨工具、跨设备走。**

许多长期记忆方案依赖每轮会话的 Hook，在用户输入后自动拼接猜测性的召回片段，或在后台运行大模型默默改写摘要——不仅容易给对话制造无关噪音、干扰主力模型判断，也让个人长期上下文沦为黑盒。

TacitContext 默认保持静默：只在用户级指令文件（如 `AGENTS.md` / `CLAUDE.md`）里维护一个极薄的静态托管区块，常驻你的核心习惯、领域触发器与活跃主线索引，不向每轮对话追加额外提示词。当 Agent 真正需要某套领域规则、主线交接状态、知识沉淀或过往历史对话时，再经 `tacit` CLI 按需检索与精读。所有具备文件读写与 shell 操作能力的 Agent 客户端都能接入，并支持按机器和客户端粒度过滤全局规则投影。

全部内容以标准 Markdown（`context/`）与脱敏 JSONL（`raw/`）存于你自己的本地双私有 Git 仓库，由单进程私网服务承载，附带浅/深双主题 Web 控制台（本机默认 `http://127.0.0.1:18888`）。

<details>
<summary>界面截图（浅色 / 深色）</summary>

| | 浅色 | 深色 |
| :---: | :---: | :---: |
| **概览** | ![概览 — 浅色主题](docs/images/screenshots/overview-light.png) | ![概览 — 深色主题](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — 浅色主题](docs/images/screenshots/pages-light.png) | ![Pages — 深色主题](docs/images/screenshots/pages-dark.png) |

</details>

## 人与 Agent 如何协作

TacitContext 是一套**半自动、人机共治**的上下文底座：采集、索引与同步在后台自动完成，规则维护、知识沉淀与按需检索则由你和主力 Agent 围绕四层上下文协作完成。日常使用时你不需要记命令，只需用自然语言告诉 Agent 你要做什么，由它判断该从哪一层取信息、把新结论写回哪一层：

- **Persona（个人规则）** — *你是谁、如何配合你*
  记录你的长期红线、工作习惯、设备环境，以及特定场景下要遵守的规矩。每次开新对话时，核心部分由托管区块自动就位；进入特定场景后，Agent 再按需加载对应领域的详细规则。**修改这里的规则必须先经过你明确同意**，Agent 不会静默改写。
- **Workstreams（工作主线）** — *你正在推进的事*
  记录进行中事务的背景、约定、最新进展与交接日志。你让 Agent 为某件事建好主线后，换工具或换设备时，新会话里的 Agent 都能读取主线并接上最新进度；阶段收尾时更新，做完后归档。
- **Pages（知识沉淀）** — *值得长期保留的结论*
  你与 Agent 共建的个人知识库，技术决策、排错经验、科研笔记、项目资料等任何值得跨会话留存的内容都可以写在这里。Agent 在任务中顺手沉淀，在相关话题出现时先检索再参考；过时的页面在原处更新或删除。
- **Transcripts（历史对话，归档于 `raw/`）** — *你说过的话都有底*
  采集插件在后台自动脱敏归档各客户端与设备上的原始对话，只作兜底安全网。即使当时没有总结进 Pages，日后也可以让 Agent 回查具体对话片段。

协作通常是这样发生的：你在任意客户端提一句“继续上次那个部署问题”，主力 Agent 先读托管区块里的主线索引，再取回对应的交接状态；问题解决后你让它“把这次的结论记下来”，它会把结果写进 `pages/` 并视情况更新主线；如果你希望以后所有客户端都默认按新规矩执行，它会先征求你的同意，再修改 `persona.md`。

这套协作不依赖任何特定客户端或模型：托管区块写在各客户端自己的指令文件里，读写只用 `tacit` CLI 与普通文件操作，规则、主线和知识都以 Markdown 存在你自己的 Git 仓库中。无论换用哪个 Agent 客户端、切换哪家模型，长期上下文都原样跟随，不会被单一客户端或模型厂商锁定。

> **适合谁**：适合重视上下文洁净度、偏好与 Agent **透明共治**的用户——把个人规则与知识当作笔记或代码一样由你与 Agent 共同维护。如果你更偏好零干预的全自动后台记忆，那与本项目的设计取向不同。

## 快速开始

预编译发行包为自包含二进制（`osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`），核心服务运行期只需 `PATH` 中有 `git`；多机同步、后台常驻与完整配置见 [`docs/operations.md`](docs/operations.md)。

> **也可以让 AI Agent 代劳**，把下面这段发给它：

```text
请阅读 https://github.com/kearril/tacit-context 的 README 及其中提到的文档，在本机部署 TacitContext 并配置 `tacit serve` 后台常驻；写入模型端点、远端地址或客户端配置前先与我确认。
```

1. **安装**：用包管理器安装 `tacit`，或从 [Releases](https://github.com/kearril/tacit-context/releases) 下载对应架构的压缩包：

   ```bash
   # Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
   brew install kearril/tap/tacit

   # Scoop (Windows x64)
   scoop bucket add kearril https://github.com/kearril/scoop-bucket
   scoop install tacit
   ```

   包管理器与发行包不含采集插件。采集完全由外部插件驱动：插件自行决定数据源、过滤规则与采集粒度；客户端日志格式变化时，修改本地插件即可，不必等待 TacitContext 发版。仓库附带三份作者日常自用的参考脚本（`claude.py`、`omp.py`、`antigravity.py`，分别对应 Claude Code、Oh My Pi、Antigravity CLI），放到 `~/.tacit/plugins/` 即可使用或按需修改；Desktop 版或其他客户端可按 [`docs/capture-plugins.md`](docs/capture-plugins.md) 自行编写。**推荐为常用客户端部署**：在 `config.yaml` 或 Web 设置页填入对应 `capture` 命令后，服务会自动采集并在落盘前统一脱敏归档到 `raw/`；无需配齐辅助模型即可在 Web 的 Raw 页浏览。

2. **初始化并启动**：初始化双仓库后启动服务：

   ```bash
   tacit init
   tacit serve
   ```

3. **打开并配置**：本机浏览器打开 `http://127.0.0.1:18888/`（仅接受回环与私网来源访问），在设置页添加各客户端（独立 `contextFile`）与两个辅助模型（可现场探活）；也可以直接编辑 `~/.tacit/config.yaml`（字段与示例见 [`docs/operations.md`](docs/operations.md)）。未配齐模型时服务仍可启动，完整检索暂不可用。

   打开各客户端 `contextFile`，确认已出现 `<!-- tacit:begin ... -->` 托管区块即完成部署。可选检查：`tacit check` 校验配置与 `context/` 仓库，`tacit probe` 实际请求已配置的模型端点。Agent 随时可运行 `tacit guide` 获取写入指南，或 `tacit --help` 查看全部命令。

## 基准表现

生产检索管线实测（`harrier-oss-v1-0.6b` + `jev-latest`，`abstainThreshold = 0.85`）：

| 数据集 | 规模 | Recall@5 | Hit@1 | MRR |
| :--- | :--- | ---: | ---: | ---: |
| 内置语料（`own`） | 92 题（73 正 / 19 负） | **100.0%** | **100.0%** | **1.000** |
| LongMemEval-S | 487 题（458 正 / 29 负） | **90.1%** | **92.6%** | **0.935** |
| LoCoMo | 1,982 题（全正例） | **86.6%** | **78.8%** | **0.839** |

单进程本地引擎（Apple Silicon 参考环境，2,000 个切块、1024 维向量）FTS5 检索 P50 为 **0.44 ms**，混合召回 P50 为 **4.44 ms**，端到端本地管线 P50 为 **4.48 ms**。以上为**单轮静态检索**基准；实际使用中主力 Agent 可结合多轮工具调用、沿 `[[slug]]` 跳链或 `tacit raw search --fast` 精确查词按需补全。完整类别拆解、阈值扫描与复现方法见 [`docs/benchmarks.md`](docs/benchmarks.md)。

## 文档导航

- [`docs/design.md`](docs/design.md) — 系统核心设计：四层模型、独立双管道检索、托管区块投影、双仓同步与安全边界
- [`docs/operations.md`](docs/operations.md) — 数据布局、文件格式速查、`config.yaml` 参数表、多机同步、维护、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — 语言无关的原始对话采集插件协议（v1.1，`stdin` JSON / `stdout` NDJSON）与零第三方依赖 Python 3 参考插件
- [`docs/development.md`](docs/development.md) — 程序集边界、插件与前端工程约定、测试接缝
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索召回与本地性能基准基线及复现方法
- [`CHANGELOG.md`](CHANGELOG.md) — 中英双语版本更新日志

## 许可与反馈

采用 [Apache License 2.0](LICENSE) 发布；问题与建议欢迎提交至 [GitHub Issues](https://github.com/kearril/tacit-context/issues)。
