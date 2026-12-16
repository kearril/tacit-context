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

许多长期记忆方案依赖每轮会话的 Hook，在用户输入后自动拼接猜测性的召回片段，或在后台运行大模型默默改写摘要——不仅容易给对话制造无关噪音、干扰主力模型判断，也让个人上下文沦为黑盒。

TacitContext 默认保持静默。它仅通过极薄的静态托管区块，把你的核心习惯、领域触发器与活跃主线索引安静地放在上下文里，不向用户输入追加额外提示词；每当 Agent 真正需要某套领域规矩、主线交接状态、沉淀手册，或另一台设备上的历史对话时，再经 `tacit` CLI 主动精准检索与精读——本地混合召回配合单次概率门控弃答，零后台生成式 LLM 开销。

全部内容以标准 Markdown（`context/`）与脱敏 JSONL（`raw/`）存于你自己的本地双私有 Git 仓库，由单进程私网服务承载，内置嵌入式 SQLite FTS5 + SIMD 向量索引与清爽的浅/深双主题 Web 控制台。

<details>
<summary>界面截图（浅色 / 深色）</summary>

| | 浅色 | 深色 |
| :---: | :---: | :---: |
| **概览** | ![概览 — 浅色主题](docs/images/screenshots/overview-light.png) | ![概览 — 深色主题](docs/images/screenshots/overview-dark.png) |
| **Pages** | ![Pages — 浅色主题](docs/images/screenshots/pages-light.png) | ![Pages — 深色主题](docs/images/screenshots/pages-dark.png) |

</details>

## 日常如何使用

TacitContext 是一套**由你与主力 Agent 共治**的轻量上下文底座——**人定规矩与把关，Agent 顺手沉淀与按需检索，采集插件自动归档兜底**：

- **开新对话，静默就位**：各客户端通过极薄的静态托管区块共享核心规则、领域入口与活跃主线摘要，无需反复自我介绍，也不向每轮输入注入猜测性片段。
- **遇到细节，按需拉取**：进入特定领域、接续跨设备主线或回查历史排错时，Agent 主动经 `tacit` CLI 检索对应规范、沉淀页面（`context/`）或跨端原始对话（`raw/`）。
- **协作沉淀，显式可控**：任务阶段收尾、踩坑或定下决策时，由 Agent 顺手写入 `pages/` 或更新主线状态；长期偏好变更经你确认后再写入 `persona.md`。
- **自动兜底，偶尔修剪**：外部采集插件在后台自动脱敏归档各客户端原始对话进 `raw/`（忘了主动记录也能跨端找回）；平时只需偶尔在 Web 控制台或对话里归档完结主线、清理过时页面，保持上下文常青。

> **适合谁**：适合重视上下文洁净度、希望与 Agent 共同掌握上下文主权的用户——把个人规则与知识当作笔记或代码一样透明维护。如果你更偏好零干预的全托管后台记忆，那与本项目的设计取向不同。

## 快速开始

预编译发行包为自包含二进制（`osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`），运行期仅需本机 `PATH` 中有 `git`。

### 方式一：让 AI Agent 自动安装配置

```text
请阅读 https://github.com/kearril/tacit-context 的文档，在当前机器上安装并初始化 TacitContext，配置 `tacit serve` 后台常驻运行，并协助我完成客户端接入、两个辅助模型以及可选的多机 Git 同步配置。涉及模型端点或远端仓库地址时，先向我确认再执行。
```

### 方式二：包管理器安装

```bash
# Homebrew (macOS Apple Silicon / Linux x64 / Linux ARM64)
brew install kearril/tap/tacit

# Scoop (Windows x64)
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

> 手动下载、校验与从源码构建见 [`docs/operations.md`](docs/operations.md)。

### 3 步跑通

```bash
tacit init     # 初始化双仓库与配置（多机接入可加 --context-remote / --raw-remote）
tacit serve    # 启动本地服务，浏览器打开 http://127.0.0.1:18888/
```

服务启动后，Web 控制台默认运行在 `http://127.0.0.1:18888`（可在 `config.yaml` 中修改端口）。进入 **设置**（`http://127.0.0.1:18888/ui/settings`）填入两个轻量辅助模型（支持直测连通性）、添加客户端并点击 **重启** 即可生效：
- **嵌入模型（Embedding）**：OpenAI Embeddings 协议，用于语义召回（如 `harrier-oss-v1-0.6b`、`Qwen3-Embedding`、`BGE-M3`）。
- **决策模型（Decision）**：System One 协议或 `provider: cloudflare`，用于单次概率精排与弃答（如 `jev-latest`、`clef`）。

Agent 随时可运行 `tacit guide` 获取完整写入指南，或 `tacit --help` 查看全部命令。

## 基准表现

生产检索管线实测（`harrier-oss-v1-0.6b` + `jev-latest`，`abstainThreshold = 0.85`）：

| 数据集 | 规模 | Recall@5 | Hit@1 | MRR |
| :--- | :--- | ---: | ---: | ---: |
| 内置语料（`own`） | 92 题（73 正 / 19 负） | **100.0%** | **100.0%** | **1.000** |
| LongMemEval-S | 487 题（458 正 / 29 负） | **90.1%** | **92.6%** | **0.935** |
| LoCoMo | 1,982 题 | **86.6%** | **78.8%** | **0.839** |

单进程本地引擎（2,000 切块、1024 维向量）FTS5 检索 P50 为 **0.44 ms**，混合召回 P50 为 **4.44 ms**，端到端本地管线 P50 为 **4.48 ms**。以上为**单轮静态检索**基准；实际使用中主力 Agent 可结合多轮工具调用、沿 `[[slug]]` 跳链或 `tacit raw search --fast` 精确查词按需补全。完整类别拆解、阈值扫描与复现方法见 [`docs/benchmarks.md`](docs/benchmarks.md)。

## 文档导航

- [`docs/design.md`](docs/design.md) — 系统核心设计：四层模型、独立双管道检索、托管区块投影、双仓同步与安全边界
- [`docs/operations.md`](docs/operations.md) — 数据布局、文件格式速查、`config.yaml` 参数表、多机同步、维护、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — 语言无关的原始对话采集插件协议（v1.1，`stdin` JSON / `stdout` NDJSON）与零依赖 Python 3 参考插件
- [`docs/development.md`](docs/development.md) — 程序集边界、插件与前端工程约定、测试接缝
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索召回与本地性能基准基线及复现方法
- [`CHANGELOG.md`](CHANGELOG.md) — 中英双语版本更新日志

## 许可与反馈

采用 [Apache License 2.0](LICENSE) 发布；问题与建议欢迎提交至 [GitHub Issues](https://github.com/kearril/tacit-context/issues)。
