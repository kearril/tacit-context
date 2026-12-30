<div align="center">
  <img src="docs/images/logo.png" width="84" alt="TacitContext" />
  <h1>TacitContext</h1>
  <p>一个开源的、面向个人的 Agent 长期上下文管理系统，由 Markdown 与私有 Git 存储。<br />让你在不同的 Agent 客户端和多台机器之间共享全局规则、项目进度、经验笔记与脱敏历史对话。</p>
  <p>
    <a href="https://github.com/kearril/tacit-context/releases"><img src="https://img.shields.io/github/v/release/kearril/tacit-context?include_prereleases&style=flat-square&label=version&color=4C566A" alt="Version" /></a>
    <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-5E81AC?style=flat-square" alt="License" /></a>
    <img src="https://img.shields.io/badge/platform-macOS%20%7C%20Windows%20%7C%20Linux-434C5E?style=flat-square" alt="Platforms" />
  </p>
  <p>
    <a href="README.md">English</a> · <strong>简体中文</strong>
  </p>
</div>

<br />

- **数据归你，不绑工具**：全部内容保存在本机两个私有 Git 仓库——`context/`（纯 Markdown 规则、进度与笔记）和 `raw/`（脱敏历史对话 JSONL）；SQLite 只是随时可重建的本地检索缓存。
- **平时克制，用时精准**：每个客户端的全局 `CLAUDE.md` / `AGENTS.md` 里只自动维护极薄一段入口（外面的手写内容字节级保留）；知识与历史对话平时零占用，按需检索、按行精读。
- **零黑盒改写，搜不到不硬凑**：后台不用大模型改写或总结你的笔记，凭据落盘前按 Gitleaks 规则集强制脱敏；单轮检索在 LongMemEval-S 458 道正例中漏检为 **0**，本地混合召回 P50 **4.64 ms**。
- **轻量原生，外置采集**：单进程自包含二进制（运行期只需 `git`），随包提供三端原生系统托盘（Linux 零 GTK 依赖）；采集走语言无关的外部脚本，客户端日志改格式只需改脚本。

## 日常使用场景

### 1. 开新对话，规则和环境跟着人走

长期偏好、红线、常用工具和按领域触发的细则集中在 `context/persona.md`。给条目加上机器或客户端标签，TacitContext 自动把适用当前环境的那几条同步进对应客户端的全局 `CLAUDE.md` / `AGENTS.md`。特定领域的长规则只在全局规则文件里留一行提醒，聊到相关场景时 Agent 才读取全文。**修改 `persona.md` 必须经过你的明确同意。**

### 2. 换工具、换电脑，接着做手头的事

进行中的项目或课题在 `context/workstreams/<slug>.md` 下各自维护背景、约定、当前状态与最近几条日志。进行中的条目只在全局规则文件里挂一行简介；当你继续推进该项目时，Agent 顺着这一行拉回完整进度。

### 3. 踩过的坑和定下来的方案，随时翻出原处

排错记录、调研结论和配置经验存放在 `context/pages/<slug>.md`，支持 `[[slug]]` 互链。它们平时不占对话窗口，也不依赖额外的搜索索引；需要时 Agent 通过 `tacit page list` 浏览按主线分组、带一行摘要的全量目录，再用 `tacit page show <slug>` 打开正文及双向出链/反链。

### 4. 翻旧账：查笔记外聊过、敲过的原话和命令

接上采集脚本后，各客户端的历史对话自动脱敏归档到独立私有仓库 `raw/`（敏感信息替换为 `[REDACTED]`）。`raw/` 永不自动塞进对话，按需支持三种方式回查：语义检索（带置信百分比与次级行号线索）、精确词法查词（零模型，支持前缀通配与工具行命中），以及按轮次折叠的会话目录，定位后再展开前后几轮。

> **网页端只读共享**：`context/` 独立且精炼，接入支持读取 GitHub 私有仓库的网页或移动端 AI 即可作为只读背景（单独接 `context/`，保留 `raw/` 在本地）。

### 实际效果

写入全局规则文件（如 `~/.claude/CLAUDE.md`）的自动维护片段：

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
<!-- tacit:end -->
```

按需浏览与回查（`raw/` 默认返回 8 位短句柄 `raw:<hash8>` 和精确行号）：

```text
$ tacit page list
query-latency (active, 1)
  postgres-slow-query  2026-10-06  PostgreSQL 连接池耗尽与慢查询积压 — 开启 pg_stat_statements 定位 event_logs 慢查询并加 statement_timeout

Standalone (1)
  cloud-snapshot-backup  2026-10-02  云端快照备份策略 — 每日增量快照与保留 30 天轮转规则

$ tacit raw search "为什么决定给应用账号加 statement_timeout" --since 30d
1. raw:a1b2c3d4#L28-41  (94% · 2026-10-06 · dev-box/claude · api-service)  排查早高峰连接池超时
   Match: ... assistant: 给应用账号设 statement_timeout = '15s' 切断失控长查询。
   Also: #L67-79

$ tacit raw outline raw:a1b2c3d4
T1  L2-11 [09:04]  user: 早高峰接口大量报 connection pool exhausted，先帮我定位
    assistant (1.2k · 3 tools): 开启 pg_stat_statements 查出三条慢查询...
```

拿到行号后用 `tacit raw show raw:a1b2c3d4#L28-41 --around 1` 扩读前后轮次，超长输出与连续工具调用自动折叠；精确关键词直接用 `tacit raw find "timeout*"`。

## 安装与快速启动

预编译包覆盖 `osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`，运行期仅需 `PATH` 中有 `git`。

> **未签名与未公证说明**：预编译二进制暂未做 Apple 公证与 Windows 代码签名（macOS 产物仅做 ad-hoc 签名）。建议优先通过 `brew` / `scoop` 安装；若直接从 Releases 下载压缩包，macOS 遇无法验证开发者提示可执行 `xattr -cr <解压目录>`，Windows 遇 SmartScreen 提示点「更多信息 → 仍要运行」。所有发行包均附带 `.sha256` 校验和与 GitHub 构建来源证明（`gh attestation verify <压缩包> --repo kearril/tacit-context`）。

> **让 AI Agent 代劳部署（推荐）**：把下面这段发给有命令行权限的 Agent，它会按文档完成安装、启动、客户端接入和采集插件配置（写入模型端点、远端地址、插件命令或全局规则文件前会先与你确认）：
>
> ```text
> 请阅读 https://github.com/kearril/tacit-context 的 README 及其中提到的文档，在本机部署 TacitContext 并配置后台常驻；按需为我的客户端配置原始对话采集插件（参考 plugins/capture/ 或按 docs/capture-plugins.md 编写）。写入模型端点、远端地址、插件命令或全局规则文件前先与我确认。
> ```

### Windows

```powershell
scoop bucket add kearril https://github.com/kearril/scoop-bucket
scoop install tacit
```

从开始菜单打开 **TacitContext**，自动初始化、启动托盘与后台服务；开机自启在托盘菜单勾选即可。

### macOS

```bash
brew install kearril/tap/tacit
tacit tray
```

托盘菜单可勾选开机自启。若想同时生成可用 Spotlight 搜索打开的 `~/Applications/TacitContext.app` 并注册托盘登录自启，改跑 `tacit service install --tray`。

### Linux

```bash
brew install kearril/tap/tacit
```

也可从 [Releases](https://github.com/kearril/tacit-context/releases) 下载对应架构压缩包解压。

- **桌面环境**：`tacit tray`（零 GTK 依赖，菜单可勾选开机自启）。
- **无头服务器**：`tacit service install`（登出后常驻补一条 `loginctl enable-linger $USER`）。

### 配置客户端与模型

从托盘菜单打开本机控制台 `http://127.0.0.1:18888/`（仅放行回环与私网来源），在设置页添加各客户端独立的全局规则文件（如 `~/.claude/CLAUDE.md`）：

- **推荐配齐两个模型**：填入 OpenAI Embeddings 兼容的 **embedding 模型**与 TypeSafe System One 或 Cloudflare `clef` 的 **decision 模型**并探活，解锁 `raw/` 的语义检索与概率弃答。仅配单侧时 `raw search` 自动沿可用路径运行并在 `notes` 标注原因；未配模型也能直接用规则同步、`workstreams/` / `pages/` 浏览（`context/` 三层为纯文件直读）及 `raw find` / `raw outline` / `raw locate`。

### 启用原始对话自动采集（推荐）

接上采集脚本后，跨端历史对话会自动脱敏归档到 `raw/`，解锁翻旧账能力。采集协议语言无关（[`docs/capture-plugins.md`](docs/capture-plugins.md)），客户端日志格式变动时只需改本地脚本。仓库 [`plugins/capture/`](plugins/capture/) 提供三份零第三方依赖的 Python 3 参考脚本，放到 `~/.tacit/plugins/` 后在设置页或 `~/.tacit/config.yaml` 填入对应 `capture` 命令即可：

| 参考脚本 | 对应客户端 | 默认读取位置 |
| :--- | :--- | :--- |
| `claude.py` | Claude Code | `~/.claude/projects` |
| `omp.py` | Oh My Pi | `~/.omp/agent/sessions` |
| `antigravity.py` | Antigravity CLI | `~/.gemini/antigravity-cli/brain` |

脚本均支持 `--sessions-dir <路径>` 覆盖默认目录；扫描时间、新增会话数与脱敏报错可在概览页和 `tacit status` 直接查看。

### 开始使用

部署完成后，直接让已接入的 Agent 读取内置离线手册 `tacit docs how-to-use`，它会带你梳理首批 `persona.md`、主线与日常用法：

```text
请运行 `tacit docs how-to-use` 阅读内置使用手册，结合我现在已接入的客户端，带我快速上手 TacitContext。
```

## 网页控制台与系统托盘

<div align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/screenshots/overview-dark.png" />
    <img src="docs/images/screenshots/overview-light.png" alt="TacitContext Web 控制台概览" width="840" />
  </picture>
</div>

本机 `http://127.0.0.1:18888/` 提供 Nord 浅/深色控制台：

- **概览**：活跃热力图、向量覆盖率、快捷操作、客户端采集状态（报错直达日志）与占比矩阵。
- **内容浏览**：`Persona`、`Workstreams`（支持切换状态）、`Pages`（主线归属标签/筛选与详情出链反链跳转）、`Raw`，支持代码高亮、KaTeX 公式、外链标识与右侧悬浮导航。
- **设置与移动端**：分组管理客户端、模型探活与日志，顶栏提示更新；手机竖屏提供底部导航与单栏切换。

随包提供的 **`tacit-tray`** 菜单随系统语言自适应中/英，支持一键启停、打开控制台/目录/日志、切换开机自启与检查更新。

| 浅色 | 深色 |
| :---: | :---: |
| ![Pages — 浅色主题](docs/images/screenshots/pages-light.png) | ![Pages — 深色主题](docs/images/screenshots/pages-dark.png) |

## 检索表现与安全边界

`raw/` 语义检索依靠本地嵌入式引擎（SQLite FTS5 + 内存 SIMD 向量）与单次概率筛选（≤ 24 槽），搜不到直接返回空结果。以下为**单轮、无元数据过滤**静态裸搜的实测下限（`microsoft/harrier-oss-v1-0.6b` + TypeSafe `jev-1.14.0`，`abstainThreshold = 0.85`）：

| 数据集 | 规模 | Recall@5 | Hit@1 | All@5 | MRR | 正例误拒 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| 编码长对话（`coding-raw`） | 28 题（23 正 / 5 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S（纯 Raw） | 487 题（458 正 / 29 负） | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo（纯 Raw 超长对话） | 1,982 题（全正例） | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

- LongMemEval-S 458 道正例中返回结果但不含目标的**漏检为 0**；`coding-raw` 块级 `ChunkHit@1` 为 `87.0%`，零模型 `raw find` 命中率 `100.0%`。
- Apple Silicon、2,000 切块（1024 维向量）下，FTS5 P50 `0.34 ms`，混合召回 P50 `4.64 ms`，端到端本地管线 P50 `4.68 ms`。
- 完整类别拆解、阈值扫描与复现步骤见 [`docs/benchmarks.md`](docs/benchmarks.md)。

安全边界：面向单人本机或受信任私网使用，仅放行回环与私网来源，不信任 `X-Forwarded-For`；`raw/` 写入前强制按 Gitleaks 规则集脱敏；`persona.md` 必须经你明确同意才可修改。

## 文档与反馈

- [`docs/design.md`](docs/design.md) — 四层模型、纯文件直读、`raw/` 检索管道、投影规则、双仓同步与安全边界
- [`docs/operations.md`](docs/operations.md) — 数据布局、文件格式、`config.yaml` 参数、多机同步、后台服务与托盘、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — 采集插件协议（v1.1）与 Python 3 参考脚本
- [`docs/development.md`](docs/development.md) — 程序集边界、插件与前端工程约定、测试接缝
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索与性能基准基线及复现方法
- [`CHANGELOG.zh-CN.md`](CHANGELOG.zh-CN.md) — 更新日志（[English](CHANGELOG.md)）

以 [Apache License 2.0](LICENSE) 发布；问题与建议欢迎提交至 [GitHub Issues](https://github.com/kearril/tacit-context/issues)。
