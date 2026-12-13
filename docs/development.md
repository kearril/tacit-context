# TacitContext 开发指南

提供模块边界、代码地图、采集插件参考实现与测试约定、前端工程约定、测试接缝与术语速查。系统机制见 [`design.md`](design.md)，架构决策见 [`decisions.md`](decisions.md)，插件协议见 [`capture-plugins.md`](capture-plugins.md)，日常验证命令见根目录 [`AGENTS.md`](../AGENTS.md) 第 2 节。

## 1. 模块边界与代码地图

```mermaid
flowchart LR
    Agent["AI Agent"] -->|托管区块| Context["上下文文件"]
    Agent & User["用户"] -->|tacit CLI| Cli
    Agent & User -->|原生文件编辑| ContextRepo
    Browser["浏览器"] -->|/ui · /api| Host
    Cli -->|HTTP /api| Host
    Cli -->|离线命令| Core
    subgraph Host["TacitContext.Host"]
        Api["TacitHost / TacitApi / WebInterface"]
    end
    Api --> Service
    subgraph Core["TacitContext.Core"]
        Service["TacitService"]
        Writes["ContextWrites"]
        Search["ContextSearch / SearchIndex"]
        Injection["ContextInjector / ManagedBlock"]
        Capture["TranscriptCollector / CaptureMarks"]
        Sync["RepoSync / WriteJournal"]
    end
    Service --> Writes & Search & Injection & Capture & Sync
    Writes --> ContextRepo[("context/")]
    Capture --> Raw[("raw/")]
    Sync --> ContextRepo & Raw
    Injection --> Context
    Search --> Db[("cache/index.db")]
    Search --> Models["Embedding / Decision"]
```

| 程序集 | 职责与可见性 | 依赖 |
| :--- | :--- | :--- |
| `TacitContext.Core` | 全部业务规则；类型保持 `internal`，经 `InternalsVisibleTo` 仅对 `Host`、`Cli`（`tacit`）、`Benchmarks` 与测试开放 | 无 |
| `TacitContext.Host` | 薄 HTTP 入口（Kestrel、安全护栏、JSON 源生成契约、OpenAPI、`/ui` 托管），不含业务规则，仅对 `Cli` 与测试开放 | `Core` |
| `TacitContext.Cli` | CLI 入口、帮助、`AgentGuide`、日志配置与 HTTP 客户端；除离线命令（`init`、`check`、`guide`、`probe`、`help`）与 `serve` 外均经 HTTP 调用服务 | `Core`、`Host` |

### Core 子目录速览

| 目录 | 核心职责 |
| :--- | :--- |
| `Settings/`、`Configuration/` | `SettingsLoader` 严检 `config.yaml`；`ConfigFile` 按固定顺序只落盘非默认项；`SettingsEditor` 组装 `/api/settings` 与哈希校验；`ClientPresets`；`TacitInit` |
| `Documents/` | `PersonaText`、`WorkstreamText`、`PageText`、`ApplyTags`、`ContextCheck`（`tacit check`，含格式、双目录死链与高置信度秘钥校验） |
| `Writing/`、`Decisions/` | `ContextWrites`（主线原子写入与历史重放）、`CredentialCheck`（写入硬检与高置信度检查子集）、`WorkstreamEdit` / `MarkdownEdit` |
| `Search/`、`Index/` | `SearchIndex`（schema `v2-4`、`raw_sessions`、`Pooling=False`、SQL 预过滤、`--fast` 窗口分组、损坏自愈、`Rebuild`）、`Chunker`（Page 行号与 Raw 三路分离切块）、`RawTimeRange`、`ContextSearch`（独立 Pages/Raw 管道、17 选 1 决策精排与精简卡片渲染） |
| `Transcripts/`、`Injection/` | `TranscriptCollector`（Capture Plugin Protocol v1 子进程执行、宿主安全校验、原子提交）、`CaptureMarks`（独立 `state/capture.db`）、`Redaction`、`TranscriptFiles`（O(1) 头尾读）；`ContextInjector` + `ManagedBlock` + `ResidentBlock` + `TextFile`（UTF-8 无 BOM / LF） |
| `Sync/`、`Service/`、`Models/` | `RepoSync` + `WriteJournal`（`Tacit-Op` trailer 防重放）；`ContextReads`（注入 `SearchIndex`）/ `ActivityReads` / `TacitService`（含 `ClearRawAsync` 与同步 Raw 索引刷新）；`ModelClient`（429/5xx/网络短重试） |

### 外部采集插件（`plugins/capture/`）
核心不再内置任何客户端解析器；新增或调整客户端采集均通过外部插件完成（完整协议见 [`capture-plugins.md`](capture-plugins.md)）：
1. 参考 `plugins/capture/{claude,omp,antigravity}.py`（纯标准库 Python 3，零第三方依赖），实现 `stdin` 读 JSON → `stdout` 逐行输出 `session` / `skip` / `waiting` NDJSON；
2. 默认推荐粒度为 `meta(title, cwd)` + `user` + `assistant` + 仅行动类 `tool`（命令与写/改文件），在插件侧过滤子代理、`thinking`、工具输出与只读探测；
3. 按需在 `Settings/ClientPresets.cs` 补充上下文文件与推荐 `sessionsDir` 预设；
4. 在 `plugins/capture/test_plugins.py` 补齐脱敏夹具测试并通过 `python3 -m unittest discover -s plugins/capture -v` 验证。

## 2. 前端工程约定（`web/`）

- **契约与请求**：`web/openapi.json` 为 `/api/openapi.json` 快照，`bun run generate` 生成 `src/api/schema.ts`；所有请求统一经 `src/api/client.ts`（`api` / `call`）与 `src/api/queries.ts` 发出。
- **路由**：概览（`/ui/`）、`Persona`（`/ui/persona`）、`Workstreams`（`/ui/workstreams/:name?`）、`Pages`（`/ui/pages/:slug?`）、`Raw`（`/ui/raw/*`）、设置（`/ui/settings` 与 `/ui/settings/logs`）、关于（`/ui/about`），集中在 `src/app/router.tsx` 与 `src/lib/routes.ts`；非首屏页面按路由懒加载。
- **文案与结构词**：所有界面文案（含 `aria-label` / `placeholder` / `title`）集中在 `src/copy/`，组件不写中文硬编码。上下文文件结构词（`Persona`、`Workstreams`、`Pages`、`Raw`、`Must`、`Defaults`、`About me`、`Capabilities`、`Domain`、`Trigger`、`Background`、`Conventions`、`State`、`Log` 等）保持英文原文不翻译，确保与白盒文件一致。
- **组件与双主题系统**：基于 `shadcn/ui`（`@base-ui/react` 底座）+ Tailwind CSS v4 + `lucide-react`（客户端单色小图标来自 `@lobehub/icons-static-svg`），所有打包依赖须通过 `vite.config.ts` 中 `rollup-plugin-license` 白名单校验。浅色/深色/跟随系统语义令牌集中在 `src/styles/index.css` `@theme`，使用系统无衬线与等宽字体栈（零本地字体包），主题偏好存浏览器 `localStorage`（`src/lib/theme.ts`）并在 `index.html` 同步初始化防闪白；所有动效遵循 `prefers-reduced-motion`。
- **开发实例与测试**：`bun run dev` 强制要求 `TACIT_SERVICE_PORT` 防止误连真实上下文，日常用 `just web-dev`（独立 `.dev/home`，服务 `18990` + Vite `5199`，`just dev-reset` 清空，局域网主机名放根目录 `.env` 的 `TACIT_DEV_HOSTS`）。Vitest 用 Node 测纯逻辑、jsdom + Testing Library 测端到端页面交互（仅在 `fetch` 边界模拟服务响应）。

## 3. 测试接缝与内置措辞

所有自动化测试使用进程内替身（`ReleaseDouble`、`ModelDouble`、本地临时裸仓）与 `FixedTime`，不访问公网或真实模型：
- **`Core.Tests`**：独立临时 `TestHome` + 真实 `git`，通过 `TacitService.IdleAsync()` 与手动 `OnFileChanged` 确定性断言后台任务；
- **`Host.Tests`**：真实 `TacitHost` + `PeerClients` 验证私网来源、DNS 重绑定、设置契约、503 拒收与 `OpenApiTests` 快照；
- **`Cli.Tests`**：经 `CommandLine.RunAsync` + `CliConsole` 验证解析、帮助目录对齐与完整读写检索闭环；
- **`Benchmarks.Tests`**：校验基准语料与评测逻辑（详见 [`benchmarks.md`](benchmarks.md)）。

> **macOS 提示**：首次跑 Host/CLI 测试需添加 `127.0.0.2` 回环别名（`sudo ifconfig lo0 alias 127.0.0.2 up`）。修改 `build/*.sh` 需兼容 macOS 自带 bash 3.2。

**内置英文措辞**：托管区块引导、CLI 帮助、`AgentGuide.cs` 与决策指令统一使用英文。`ContextSearch` 的决策指令（`PageInstructions` / `RawInstructions`，`abstainThreshold = 0.85`）与决策模型标定结果（基准用 TypeSafe `jev-latest`）绑定，改措辞后须重跑回归标定。

## 4. 易混术语速查

| 中文 | 英文 | 不用 |
| :--- | :--- | :--- |
| 上下文仓 / 提炼层 | Context repo / `context/` | 记忆库、知识库 |
| 原始对话 / 原始仓 | Transcripts / `raw/` | 聊天记录、日志库、trace |
| 画像 / 领域规则 | Persona / Domain rules | 人设、场景提示 |
| 主线 / 交接记录 | Workstream / Log | 项目、流水账、日报 |
| 细节页 / 页头 / 摘要 | Page / Header / Summary | 笔记、卡片、front matter |
| 适用标签前缀 | Apply tags (`{expr}`) | 环境标签、作用域码 |
| 派生索引 / 切块 / 弃答阈值 | Derived index / Chunk / Abstain threshold | 数据库、分片、最低分 |
| 托管区块 / 上下文文件 | Managed block / Context file | 注入区、系统提示、配置文件 |
| 嵌入模型 / 决策模型 / 降级 | Embedding model / Decision model / Degraded | 小模型、reranker、分类器 |
| 常驻服务 / 管理 API / 主机白名单 | Service (`tacit serve`) / API / Allowed hosts | 守护进程、MCP 服务、CORS 白名单 |
