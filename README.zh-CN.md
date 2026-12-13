<div align="center">
  <img src="docs/images/logo.png" width="88" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>围绕人本身、跨客户端的本地白盒个人上下文层。以纯 Markdown 与脱敏 JSONL 存于本地 Git 仓库，通过轻量 CLI 与托管上下文区块接入任意 AI Agent，兼顾单端高精度体验与跨客户端、多设备无痛共享。</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC" alt="License" /></a>
    <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Bun-Web_UI-14151a?logo=bun&logoColor=fbf0df" alt="Bun" />
    <img src="https://img.shields.io/badge/CLI-Git%20Backed-2E3440" alt="CLI + Git" />
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E" alt="Platforms" />
  </p>
  <p>
    <a href="README.md">English</a> · <strong>简体中文</strong>
  </p>
</div>

## 为什么做 TacitContext

**个人上下文属于人本身，不应锁死在单一厂商、客户端或代码仓库里。**

当你长期与 AI 协作处理科研、运维、写作、规划与软件开发等持续事务时，厂商云端或客户端私有的内置上下文往往有两个问题：一是**黑盒不可控**——你不知道它悄悄记了什么、改写了什么，也难以手动校准；二是**难以带走**——换一个模型、多开一个客户端或换了一台设备，你的偏好、踩过的坑和正在推进的脉络就得从头讲一遍。

TacitContext 将个人上下文从工具里抽离出来，变成归你所有、人眼可读、Git 留痕的本地资产。即便你**只在一台设备、一个客户端**上使用，它提供的白盒可控、零后台生成开销、原始对话兜底与可验证的高精度检索，本身也足以撑起长期可靠的个人上下文体验；当你同时使用多个通用或开发类 Agent、在多台设备间切换时，同一份上下文无需重复配置即可自然共享。

## 设计亮点与差异化

- **围绕人本身，而非单一代码库或编程任务**：大多数规则与上下文工具绑在单个代码仓库或编码会话里；TacitContext 围绕用户本人及其所有持续事务（研究、规划、运维、写作、开发等）组织上下文，兼容通用个人 Agent（如 Hermes）与各类开发客户端，让上下文真正跟着人走。
- **纯 CLI + 托管区块，彻底去协议粘合**：不维护 MCP 服务端（避免每轮对话加载冗长工具 schema 占用上下文），也不维护脆弱的客户端 Skill 符号链接。只要 Agent 能运行命令、读取上下文文件即可零摩擦接入；同一份画像支持 `{machine,client|client}` 表达式过滤，各端只加载与自身相关的规则。
- **双 Git 仓白盒分层 + 全员插件化原始对话采集**：长期提炼上下文（`context/`：画像、主线、细节页）与自动采集并脱敏的原始对话（`raw/`）拆分为两个独立私有 Git 仓库。提炼层保持清爽、随时可用任意编辑器手改；原始对话通过极薄 `stdin`/`stdout` 插件协议（`clients[].capture`，仓库 `plugins/capture/` 附带零依赖 Python 3 参考插件覆盖 Claude Code、Oh My Pi 与 Antigravity）采集，由宿主强制兜底脱敏、校验与 Git 同步，任意客户端皆可零改核心接入。
- **零后台生成式 LLM，独立双管道检索与 `--fast` 纯词法快搜**：不运行后台大模型偷偷总结或篡改已有上下文，也不产生隐性对话 Token 成本。细节页（`tacit page search`）与原始对话（`tacit raw search`）独立检索：Raw 管道支持 SQL 元数据前置过滤（`--machine`、`--client`、`--cwd`、`--since`、`--until`）、零模型调用的 `--fast` 纯 FTS5 快搜，以及带真实本地日期与时序偏好指令的 17 选 1 决策精排；`tacit raw show` 渲染干净 Markdown 对话并默认折叠连续工具调用。
- **单进程零外置库，私网开箱即用**：内置 SQLite FTS5 全文与零拷贝 SIMD 向量派生索引（可随时删库重建），双仓直接通过你的私有 Git 远端多机同步（含写入冲突自动重放）；面向个人局域网与私网（如 Tailscale）免登录直连，辅以 `tacit check` 高置信度秘钥校验、主线写前凭据拦截与采集自动脱敏。
- **白盒纸面书桌 Web 界面**：把上下文仓从冷冰冰的目录树变成一本可随时翻看的纸面书桌——按天回看对话与记下的事、浏览常青细节页与原始对话、在浏览器直测模型并即时重启生效，底层附带可按需开关的原生 WebGL2 纸面质感引擎。

## 基准表现

仓库内置可复现基准套件 [`benchmarks/TacitContext.Benchmarks`](docs/benchmarks.md)，所有召回与弃答数据均在真实检索管线上测得（嵌入模型 `qwen3-embedding-0.6b/Q8` + 决策模型 `jev-latest`，默认 `abstainThreshold = 0.85`）：

| 数据集 | 样本规模 | Recall@5 | Hit@1 | All@5 | MRR | 正例误拒 | 负例弃答 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| 内置语料（`own`） | 92 题（73 正 / 19 负） | **99.3%** | **100.0%** | 98.6% | **1.000** | **0.0%** | 89.5% |
| LongMemEval-S（全量） | 487 题（458 正 / 29 负） | **83.2%** | **88.4%** | 74.7% | **0.893** | 9.4% | 65.5% |
| LoCoMo（全量） | 1,982 题（全正例，含 446 对抗题） | **86.1%** | 81.5% | 81.6% | **0.852** | 6.6% | — |

- **底层召回漏检率极低**：在 LongMemEval-S 全量 458 道正例中，返回结果但未命中目标的仅 2 题（**0.4%**）；单会话类目 Recall@5 达 **90.2%–98.2%**，LoCoMo `single-hop` 达 **96.4%**、`temporal` 达 **92.9%**。
- **单进程纯本地引擎开销低**：Apple Silicon M6 Release 构建、1024 维向量下（不含外部模型推理），2,000 切块规模本地 FTS5 检索 P50 为 **0.48 ms**、全文 + 向量混合召回 P50 为 **4.91 ms**、增量索引同步 **30.1 ms**。

完整按类别拆解、阈值扫描与本地复现方法见 [`docs/benchmarks.md`](docs/benchmarks.md)。

## 工作原理

### 四层上下文结构

| 层级 | 存储位置 | 内容 | 进入上下文方式 |
| :--- | :--- | :--- | :--- |
| **画像（Persona）** | `context/persona.md` | 长期红线（`Must`）、默认偏好（`Defaults`）、个人背景（`About me`）、工具环境（`Capabilities`）与按场景触发的 `Domain` 规则 | 按当前机器与客户端过滤后注入托管区块；`Domain` 仅注入触发器，正文按需经 `tacit persona <domain>` 读取 |
| **主线（Workstreams）** | `context/workstreams/<slug>.md` | 持续推进事项（`Background`、`Conventions`、`State`、滚动 4 条 `Log`）与 `active \| paused \| done` 状态 | 活跃主线的一行摘要常驻托管区块；进入主线时 `tacit ws show` 读取全文并自动附带引用页摘要 |
| **细节页（Pages）** | `context/pages/<slug>.md` | 扁平存放的常青手册（`title`、`summary`、`updated`）与 `[[slug]]` 互链，原生文件直接增删改 | 按需经 `tacit page search` / `tacit page list` 检索，返回带相对路径与切块行号的精简卡片 |
| **原始对话（Transcripts）** | `raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl` | 经外部插件采集、宿主强制脱敏的 4-role 主会话归档 | 不注入上下文；按需经 `tacit raw search`（支持 SQL 过滤与 `--fast`）独立检索，经 `tacit raw show` 阅读干净对话 |

### 系统流转

```mermaid
flowchart LR
    Session["Agent 会话"] <-->|托管区块| ClientContext["客户端上下文文件"]
    Session -->|tacit 检索 / 主线 CLI| Service["TacitContext 本地服务"]
    Session -->|"原生文件编辑（persona / pages）"| ContextRepo[("context/<br>Markdown + Git")]
    Service -->|"主线写入 + 文件监听同步"| ContextRepo
    Clients["客户端原始会话"] -->|"后台采集 + 自动脱敏"| Raw[("raw/<br>JSONL + Git")]
    ContextRepo & Raw -->|增量同步| Index[("cache/index.db<br>SQLite FTS5 + SIMD")]
    Index -->|"独立 Pages / Raw 17 选 1 决策"| Service
    Service <-->|私网 HTTP| Web["纸面书桌 Web 界面"]
```

## 界面一览

<details>
<summary>展开查看纸面书桌界面截图（今天、画像、主线、细节页、原始对话、双层检索、纸面外观）</summary>

![今天 — 18 周对话热力图、日光尺与每日活动流](docs/images/today.png)

| 画像与领域规则 | 主线与交接记录 |
| :---: | :---: |
| ![画像](docs/images/memory-persona.png) | ![主线](docs/images/memory-workstreams.png) |

| 细节页与演进关系 | 原始对话阅读器 |
| :---: | :---: |
| ![细节页](docs/images/memory-pages.png) | ![原始对话](docs/images/memory-raw.png) |

| 双层混合检索 | 纸面质感外观（WebGL2） |
| :---: | :---: |
| ![双层混合检索](docs/images/memory-search.png) | ![纸面质感外观](docs/images/settings-appearance.png) |

</details>

## 安装与快速开始

运行时仅需本机 `PATH` 中有 **`git`**。预编译发行包均为**自包含二进制，无需预装 .NET 11 运行时或 Bun**，覆盖 `osx-arm64`、`win-x64`、`linux-x64` 与 `linux-arm64`。

### 方式一：让 AI Agent 自动安装与配置

如果本机已有可运行终端命令的 AI Agent，将下方提示词发给它即可：

```text
请阅读 https://github.com/kearril/tacit-context 的文档，在当前机器上安装并初始化 TacitContext，配置 `tacit serve` 后台常驻运行，并协助我完成客户端接入、两个辅助模型以及可选的多机 Git 同步配置。涉及模型端点或远端仓库地址时，先向我确认再执行。
```

### 方式二：包管理器或手动安装

**Homebrew（macOS Apple Silicon / Linux x64 / Linux ARM64）**

```bash
brew install kearril/tap/tacit
# 升级（升级前请先停止 tacit serve）
brew upgrade kearril/tap/tacit
```

**Scoop（Windows x64）**

```powershell
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
# 升级（升级前请先停止 tacit serve）
scoop update tacit
```

<details>
<summary>手动下载预编译包 / 从源码构建</summary>

**手动下载**：从 [GitHub Releases](https://github.com/kearril/tacit-context/releases) 下载对应平台发行包，校验 `.sha256`（另可用 `gh attestation verify <发行包> --repo kearril/tacit-context` 验证构建来源），解压至空目录并加入 `PATH`：

```bash
mkdir -p <安装目录> && tar -xzf tacit-<版本>-osx-arm64.tar.gz -C <安装目录>
ln -s <安装目录>/tacit ~/.local/bin/tacit
```

**从源码构建**（需要 .NET 11 SDK 与 Bun）：

```bash
dotnet publish src/TacitContext.Cli -c Release -o <安装目录>
```

构建自包含裁剪包或跳过 Web 构建的方式见 [`docs/operations.md`](docs/operations.md)。

</details>

### 3 步跑通

1. **初始化双仓库与配置**

   ```bash
   tacit init
   # 在其他设备接入已有私有双仓：
   # tacit init --context-remote <context仓库地址> --raw-remote <raw仓库地址>
   ```

2. **启动本地服务**

   ```bash
   tacit serve
   ```

   启动后访问 `http://127.0.0.1:18888/`（同局域网或 Tailscale 等私网内的其他设备也可直连）。

3. **在网页设置页完成模型与客户端配置**

   打开 **「设置」**（`/ui/settings`）填入两个辅助模型（支持保存前直测连通性），从内置预设或自定义路径添加你的客户端，点击 **重启** 即可生效。

### 辅助模型

TacitContext 检索需要 **两个轻量级 HTTP 模型**（无需 Reranker）。模型留空时服务仍可启动以便在网页填写（期间主线写入与只读命令正常可用）；配齐后启用检索，运行时若模型临时不可用，检索会自动降级为纯全文或未精排结果。

| 模型 | 职责 | 支持协议与常见参考 |
| :--- | :--- | :--- |
| **嵌入模型（Embedding）** | 为细节页（含 `title` + `summary` 上下文前缀）与原始对话生成向量，用于语义召回 | **OpenAI Embeddings**（兼容 OpenAI、Ollama、`llama.cpp`、vLLM、Cloudflare Workers AI 等）；常见参考如 `BGE-M3`（如 `@cf/baai/bge-m3`）、`Qwen3-Embedding`（如 `0.6B` / `4B`） |
| **决策模型（Decision）** | 单次概率多选打分：负责检索精排、自适应条数筛选与弃答（`17 选 1`，默认 `abstainThreshold = 0.85`），不生成自由文本 | **System One** 协议与内置 `provider: cloudflare` 适配；常见参考如 TypeSafe `jev-latest`、Cloudflare `clef` / `clef-flash`（`@cf/cloudflare/clef`、`@cf/cloudflare/clef-flash`） |

> 任意兼容的本地推理服务或云端 API 均可接入。密钥可存入 `config.yaml`（设置接口永不回显明文），也可通过环境变量 `TACIT_EMBEDDING_API_KEY`、`TACIT_DECISION_API_KEY` 提供。默认阈值基于 `jev-latest` 标定，换用其他决策模型时可参阅 [`docs/configuration.md`](docs/configuration.md) 核对 `retrieval.abstainThreshold` 或直接使用默认阈值。

<details>
<summary>常用 CLI 命令、多机同步与安全边界</summary>

Agent 随时可运行 `tacit guide` 获取完整写入指南，或 `tacit <命令> --help` 查看选项：

```bash
tacit page search "缓存 TTL 抖动"            # 独立检索细节页（精简卡片 + 相对路径与切块行号）
tacit page list --limit 20                   # 按更新日期倒序列出细节页、行数与摘要
tacit raw search "sqlite 锁" --cwd my-app --since 7d   # 带过滤条件的原始对话检索（加 --fast 走零模型纯全文快搜）
tacit raw show <id>#L40-52                             # 以干净 Markdown 精读对话，默认折叠连续工具（--tools 展开）
tacit ws show <name>                                   # 读取主线完整交接记录与引用页摘要
tacit persona <domain> --client claude                 # 按需拉取领域规则
tacit raw list --cwd my-app --limit 10                 # 按最后活跃时间查看近期原始对话
tacit raw scan --force && tacit sync                   # 切机前强制采集活跃会话并同步双仓
tacit raw clear --client claude --yes                  # 清理本机指定客户端的归档与水位线
tacit check                                  # 校验配置、格式、双目录死链与高置信度秘钥
tacit status                                 # 检查版本、路径、双仓同步、模型、索引进度与客户端状态
tacit restart                                # 原地重载 config.yaml 并等待生效或回滚反馈
```

**多机 Git 同步**：为 `context/` 与 `raw/` 各自配置一个空私有 Git 远端。服务默认每 5 分钟拉取一次，遇并发写入冲突时自动在远端之上重放未推送的服务提交（旧提交留存在 `refs/tacit/replayed`），仅手改冲突时安全暂停。详见 [`docs/operations.md`](docs/operations.md)。

**私网安全边界**：服务监听 `0.0.0.0:<port>`、无登录密码，按直连套接字来源地址严格仅放行回环与私网地址（`127/8`、`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`、`fe80::/10`），不信任 `X-Forwarded-For`（请勿置于反向代理或公网负载均衡之后）；全端点校验 `Origin` 同源、`Host` 防 DNS 重绑定与写请求 JSON 类型；写入前硬拦截疑似密钥，采集落盘前自动脱敏。

</details>

## 从 v1 升级

v2 为架构级大版本（纯 CLI + 托管区块、双 Git 仓库、两类辅助模型，移除 MCP 与内置 Skill）。现有 v1 仓库请按 [`docs/migration-v2.md`](docs/migration-v2.md) 完成一次性迁移与 `tacit check` 验收。

## 文档导航

- [`docs/design.md`](docs/design.md) — 四层上下文、独立双管道检索、原生文件编辑、Web 界面与安全边界
- [`docs/decisions.md`](docs/decisions.md) — 当前有效的设计决策、权衡依据与未选方案
- [`docs/configuration.md`](docs/configuration.md) — `TACIT_HOME`、环境变量、`config.yaml` 校验与网页设置范围
- [`docs/context-files.md`](docs/context-files.md) — `context/` Markdown 与 `raw/` JSONL 文件格式
- [`docs/operations.md`](docs/operations.md) — 数据布局、双仓 Git 同步、原始会话采集、后台常驻、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — Capture Plugin Protocol v1 协议规范、官方参考插件（`plugins/capture/`）与调试方法
- [`docs/development.md`](docs/development.md) — 代码地图、测试接缝、采集插件约定、前端约定与术语速查
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索召回与索引性能基准指南与基线
- [`docs/migration-v2.md`](docs/migration-v2.md) — v1 仓库迁至 v2 手动改写手册与 `tacit check` 验收
- [`CHANGELOG.md`](CHANGELOG.md) — 中英双语版本更新日志

## 许可与反馈

采用 [Apache License 2.0](LICENSE) 开源许可发布。发行包中附带的第三方许可声明见包内 `THIRD-PARTY-NOTICES.txt`。欢迎通过 [GitHub Issues](https://github.com/kearril/tacit-context/issues) 提交问题、建议或使用反馈。
