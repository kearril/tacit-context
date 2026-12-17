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

TacitContext 是一套**半自动、人机共治**的上下文底座：采集、同步与检索在后台自动完成，规则与知识则由你和主力 Agent 围绕四层上下文协作维护。日常使用时你不需要记命令，只需用自然语言告诉 Agent 你要做什么，由它判断该从哪一层取信息、把新结论写回哪一层：

- **Persona（个人规则）** — *你是谁、如何配合你*
  记录你的长期红线、工作习惯、设备环境，以及特定场景下要遵守的规矩。每次开新对话时，核心部分由托管区块自动就位；进入特定场景后，Agent 再按需加载对应领域的详细规则。**修改这里的规则必须先经过你明确同意**，Agent 不会静默改写。
- **Workstreams（工作主线）** — *你正在推进的事*
  记录进行中事务的背景、约定、最新进展与交接日志。你让 Agent 为某件事建好主线后，换工具或换设备时，新会话里的 Agent 都能读取主线并接上最新进度；阶段收尾时更新，做完后归档。
- **Pages（知识沉淀）** — *值得长期保留的结论*
  你与 Agent 共建的个人知识库，技术决策、排错经验、科研笔记、项目资料等任何值得跨会话留存的内容都可以写在这里。Agent 在任务中顺手沉淀，在相关话题出现时先检索再参考；过时的页面在原处更新或删除。
- **Transcripts（历史对话，归档于 `raw/`）** — *你说过的话都有底*
  采集插件在后台自动脱敏归档各客户端与设备上的原始对话，只作兜底安全网。即使当时没有总结进 Pages，日后也可以让 Agent 回查具体对话片段。

协作通常是这样发生的：你在任意客户端提一句“继续上次那个部署问题”，主力 Agent 先读托管区块里的主线索引，再取回对应的交接状态；问题解决后你让它“把这次的结论记下来”，它会把结果写进 `pages/` 并视情况更新主线；如果你希望以后所有客户端都默认按新规矩执行，它会先征求你的同意，再修改 `persona.md`。

> **适合谁**：适合重视上下文洁净度、偏好与 Agent **透明共治**的用户——把个人规则与知识当作笔记或代码一样由你与 Agent 共同维护。如果你更偏好零干预的全自动后台记忆，那与本项目的设计取向不同。

## 快速开始

预编译发行包为自包含二进制（`osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`）。单机部署按以下四步完成；多机同步、系统服务后台常驻与完整配置说明见 [`docs/operations.md`](docs/operations.md)。

> **也可以让 AI Agent 代劳**：把下面这段提示词发给它，它会按同样的四步完成部署。

```text
请完整阅读 https://github.com/kearril/tacit-context 的 README、docs/design.md、docs/operations.md 与 docs/capture-plugins.md，按「安装 → 配置 → 校验 → 启动」四步在当前机器上部署 TacitContext 并配置 `tacit serve` 后台常驻。涉及辅助模型端点、多机 Git 远端地址与要接入的客户端清单时，先向我确认再写入；部署完后运行校验与验收命令并核对客户端托管区块已生成，再向我汇报结果。
```

1. **安装**：安装 `tacit` 主程序，程序自身运行只需要 `PATH` 中有 `git`：

   ```bash
   # Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
   brew install kearril/tap/tacit

   # Scoop (Windows x64)
   scoop bucket add kearril https://github.com/kearril/scoop-bucket
   scoop install tacit
   ```

   包管理器与发行包不含采集插件。如需自动归档各客户端的历史对话，从 [`plugins/capture/`](plugins/capture/) 下载对应脚本放到 `~/.tacit/plugins/`；仓库内置的参考插件面向各客户端的 CLI 版本（`claude.py`、`omp.py`、`antigravity.py`，需要 `python3`），Desktop 版或其他客户端可依据 [`docs/capture-plugins.md`](docs/capture-plugins.md) 自行编写或调整；手动下载与源码构建见 [`docs/operations.md`](docs/operations.md)。

2. **配置**：运行 `tacit init` 初始化双仓库与配置骨架（多机接入时附加 `--context-remote` / `--raw-remote`，首台机器完成首次 `tacit sync` 推送后再接入其余机器）：

   ```bash
   tacit init
   ```

   编辑 `~/.tacit/config.yaml`，为各客户端配置独立的全局 `contextFile`（不得共用）与 `capture` 插件，并填写两个辅助模型（完整字段见 [`docs/operations.md`](docs/operations.md)）：

   - **嵌入模型（Embedding）**：OpenAI Embeddings 协议完整端点 URL（如 `https://embedding.example.com/v1/embeddings`，不可只写根地址），用于语义召回（如 `harrier-oss-v1-0.6b`、`Qwen3-Embedding`、`BGE-M3`）。
   - **决策模型（Decision）**：System One 协议或 `provider: cloudflare`，用于单次概率精排与弃答（如 `jev-latest`、`clef`）。

   也可以先留空模型与客户端，第 4 步启动后到 Web 设置页（`http://127.0.0.1:18888/ui/settings`）填写；设置页内置模型探活，未配齐模型时服务仍可启动，完整检索暂不可用。

3. **校验（启动前）**：以下命令都无需启动服务：

   ```bash
   tacit check   # 离线校验 config.yaml、仓库格式、[[slug]] 死链与高置信度秘钥
   tacit probe   # 实际请求已配置的模型端点，验证连通性与响应格式
   ```

4. **启动与验收**：运行 `tacit serve`，然后确认服务与客户端托管区块都就绪：

   ```bash
   tacit serve
   # 另开终端验收：
   tacit status
   tacit raw scan --dry-run
   ```

   本地打开 `http://127.0.0.1:18888/` 即可进入 Web 控制台（服务仅接受回环与私网来源访问）；`tacit status` 会列出双仓同步、模型配置、各客户端托管区块注入与采集状态。打开各客户端 `contextFile`，确认已出现 `<!-- tacit:begin ... -->` 托管区块即完成部署。Agent 随时可运行 `tacit guide` 获取写入指南，或 `tacit --help` 查看全部命令。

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
