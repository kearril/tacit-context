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

- **数据归你，不绑工具**：全部内容保存在本机两个私有 Git 仓库——`context/`（纯 Markdown 规则、项目进度与笔记）和 `raw/`（脱敏后的历史对话）；SQLite 只是随时可重建的本地检索缓存。
- **平时克制，用时精准**：每个客户端的全局 `CLAUDE.md` / `AGENTS.md` 里只自动维护极薄一段入口（你在区块外手写的内容原样保留）；笔记与历史对话平时零占用，需要时再查、按行精读。
- **零黑盒改写，搜不到不硬凑**：后台不用大模型改写或总结你的笔记，敏感信息落盘前按 Gitleaks 规则集强制脱敏；在 LongMemEval-S 458 道有答案的测试题中 **0 漏检**，1 万条历史片段下本地检索中位耗时仅 **1.74 ms**。
- **轻量原生，外置采集**：单个可执行文件（运行只需 `git`），随包提供三端原生系统托盘（Linux 零 GTK 依赖）；采集走外部脚本，客户端日志改格式只需改脚本。

## 日常使用场景

### 1. 开新对话，规则和环境跟着人走

长期偏好、红线、常用工具和按领域触发的细则集中在 `context/persona.md`。给条目加上机器或客户端标签，TacitContext 自动把适用当前环境的那几条同步进对应客户端的全局 `CLAUDE.md` / `AGENTS.md`。特定领域的长规则只在全局规则文件里留一行提醒，聊到相关场景时 Agent 才读取全文。**修改 `persona.md` 必须经过你的明确同意。**

### 2. 换工具、换电脑，接着做手头的事

进行中的项目或课题在 `context/workstreams/<slug>.md` 下各自维护背景、约定、当前状态与最近几条日志。进行中的条目只在全局规则文件里挂一行简介；当你继续推进该项目时，Agent 顺着这一行拉回完整进度。

### 3. 踩过的坑和定下来的方案，随时翻出原处

排错记录、调研结论和配置经验存放在 `context/pages/<slug>.md`，支持用 `[[slug]]` 互相链接。它们平时不占对话窗口，也不需要额外建索引；需要时 Agent 先看项目目录和笔记列表，再按需展开对应文档及其关联笔记。

### 4. 翻旧账：查笔记外聊过、敲过的原话和命令

接上采集脚本后，各客户端的历史对话自动脱敏归档到独立私有仓库 `raw/`（敏感信息替换为 `[REDACTED]`）。`raw/` 永不自动塞进对话，按需支持三种回查方式：按意思搜索（带匹配度提示）、按关键词精确查找（不用模型也能搜命令和代码报错），以及先看会话目录再按行展开前后几轮。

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

按需浏览与回查（历史对话默认返回 8 位短编号如 `raw:a1b2c3d4` 和精确行号）：

```text
$ tacit page list
By workstream (1)
  query-latency  active  1 page  将事件表 P99 查询延迟压回 100ms 以内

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

从托盘菜单打开本机控制台 `http://127.0.0.1:18888/`（仅允许本机和局域网 / Tailscale 等私网直连访问），在设置页添加各客户端独立的全局规则文件（如 `~/.claude/CLAUDE.md`）：

- **推荐配齐两个模型**：填入 OpenAI Embeddings 兼容的 **embedding 模型**与 TypeSafe System One 或 Cloudflare `clef` 的 **decision 模型**并测试连通性，即可开启 `raw/` 的语义搜索与自动拒答（搜不到直接返回空结果，不硬凑）。只配其中一个也能降级工作；两个都不配，依然可以使用规则同步、项目进度与笔记管理，以及关键词查历史对话（`raw find` / `raw outline` / `raw locate`）。

### 启用原始对话自动采集（推荐）

接上采集脚本后，跨端历史对话会自动脱敏归档到 `raw/`，解锁翻旧账能力。采集接口不限编程语言（[`docs/capture-plugins.md`](docs/capture-plugins.md)），客户端日志格式变动时只需改本地脚本。仓库 [`plugins/capture/`](plugins/capture/) 提供三份零第三方依赖的 Python 3 参考脚本，放到 `~/.tacit/plugins/` 后在设置页或 `~/.tacit/config.yaml` 填入对应 `capture` 命令即可：

| 参考脚本 | 对应客户端 | 默认读取位置 |
| :--- | :--- | :--- |
| `claude.py` | Claude Code | `~/.claude/projects` |
| `omp.py` | Oh My Pi | `~/.omp/agent/sessions` |
| `antigravity.py` | Antigravity CLI | `~/.gemini/antigravity-cli/brain` |

脚本均支持 `--sessions-dir <路径>` 覆盖默认目录；扫描时间、新增会话数与报错信息可在概览页和 `tacit status` 直接查看。

### 开始使用

部署完成后，直接让已接入的 Agent 读取内置离线手册 `tacit docs how-to-use`，它会带你梳理首批个人规则、进行中的项目与日常用法：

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

- **概览**：活跃热力图、历史对话索引进度、常用操作以及各客户端采集状态（报错直达日志）。
- **内容浏览**：按分类查看个人规则（`Persona`）、项目进度（`Workstreams`，可直接切换状态）、经验笔记（`Pages`，按项目筛选并支持双向链接跳转）与历史对话（`Raw`），支持代码高亮与数学公式渲染。
- **设置与移动端**：管理客户端、测试模型连通性与查看运行日志，顶栏自动提示新版本；手机竖屏提供底部导航与单栏切换。

随包提供的 **`tacit-tray`** 菜单随系统语言自适应中/英，支持一键启停、打开控制台/目录/日志、切换开机自启与检查更新。

| 浅色 | 深色 |
| :---: | :---: |
| ![Pages — 浅色主题](docs/images/screenshots/pages-light.png) | ![Pages — 深色主题](docs/images/screenshots/pages-dark.png) |

## 检索表现与安全边界

历史对话搜索结合本地全文、向量检索与轻量结果筛选，找不到直接返回空结果。以下为**不加时间或项目过滤、仅搜一次**的实测下限（`microsoft/harrier-oss-v1-0.6b` + TypeSafe `jev-1.14.0`，默认拒答阈值 `0.85`）：

| 数据集 | 规模 | Recall@5 | Hit@1 | All@5 | MRR | 有答案却判空 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: |
| 编码长对话（`coding-raw`） | 28 题（23 有答案 / 5 无答案） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** |
| LongMemEval-S | 487 题（458 有答案 / 29 无答案） | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** |
| LoCoMo（超长对话） | 1,982 题（均有答案） | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** |

- LongMemEval-S 458 道有答案的测试题中 **0 漏检**；内置编码长对话集上，精准定位到目标段落的比例为 `87.0%`，纯关键词查找（`raw find`）命中率 `100.0%`。
- **真实开发对话自测参考**（200 场跨客户端真实会话，涵盖中英混杂、长链路排查与跨天续聊，共 80 道测试题，语料不公开）：首条结果即命中目标会话达 `94.5%`，直接定位到目标段落达 `81.8%`，关键词查找命中率 `100.0%`，有答案的题目零误拒。
- Apple Silicon、10,000 条对话片段（1024 维向量）下，本地检索中位耗时 `1.74 ms`（P95 `1.96 ms`，纯全文检索 `1.19 ms`）。
- 完整评测数据、调优对照与复现步骤见 [`docs/benchmarks.md`](docs/benchmarks.md) 与 [`benchmarks/experiments.md`](benchmarks/experiments.md)。

安全边界：面向单人本机或受信任私网使用，仅允许本机和局域网 / Tailscale 等私网直连访问（不信任代理转发头）；历史对话写入前强制按 Gitleaks 规则集脱敏；`persona.md` 必须经你明确同意才可修改。

## 文档与反馈

- [`docs/design.md`](docs/design.md) — 核心架构、检索机制、多端规则同步与安全模型
- [`docs/operations.md`](docs/operations.md) — 目录布局、配置文件、Git 同步、后台服务与托盘、排障与打包
- [`docs/capture-plugins.md`](docs/capture-plugins.md) — 对话采集脚本协议（v1.1）与 Python 3 参考实现
- [`docs/development.md`](docs/development.md) — 模块划分、开发约定与测试说明
- [`docs/benchmarks.md`](docs/benchmarks.md) — 检索与性能基准及复现方法
- [`CHANGELOG.zh-CN.md`](CHANGELOG.zh-CN.md) — 更新日志（[English](CHANGELOG.md)）

以 [Apache License 2.0](LICENSE) 发布；问题与建议欢迎提交至 [GitHub Issues](https://github.com/kearril/tacit-context/issues)。
