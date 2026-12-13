# TacitMemory 开发指南

提供模块边界、代码地图、新增采集格式清单、前端工程约定、测试接缝与术语速查。系统机制见 [`design.md`](design.md)，架构决策见 [`decisions.md`](decisions.md)，日常验证命令见根目录 [`AGENTS.md`](../AGENTS.md) 第 2 节。

## 1. 模块边界与代码地图

```mermaid
flowchart LR
    Agent["AI Agent"] -->|托管区块| Context["上下文文件"]
    Agent & User["用户"] -->|tacit CLI| Cli
    Agent & User -->|原生文件编辑| Memory
    Browser["浏览器"] -->|/ui · /api| Host
    Cli -->|HTTP /api| Host
    Cli -->|离线命令| Core
    subgraph Host["TacitMemory.Host"]
        Api["TacitHost / TacitApi / WebInterface"]
    end
    Api --> Service
    subgraph Core["TacitMemory.Core"]
        Service["TacitService"]
        Writes["MemoryWrites"]
        Search["MemorySearch / SearchIndex"]
        Injection["ContextInjector / ManagedBlock"]
        Capture["TranscriptCollector / SessionFormats"]
        Sync["RepoSync / WriteJournal"]
    end
    Service --> Writes & Search & Injection & Capture & Sync
    Writes --> Memory[("memory/")]
    Capture --> Raw[("raw/")]
    Sync --> Memory & Raw
    Injection --> Context
    Search --> Db[("cache/index.db")]
    Search --> Models["Embedding / Decision"]
```

| 程序集 | 职责与可见性 | 依赖 |
| :--- | :--- | :--- |
| `TacitMemory.Core` | 全部业务规则；类型保持 `internal`，经 `InternalsVisibleTo` 仅对 `Host`、`Cli`（`tacit`）、`Benchmarks` 与测试开放 | 无 |
| `TacitMemory.Host` | 薄 HTTP 入口（Kestrel、安全护栏、JSON 源生成契约、OpenAPI、`/ui` 托管），不含业务规则，仅对 `Cli` 与测试开放 | `Core` |
| `TacitMemory.Cli` | CLI 入口、帮助、`AgentGuide`、日志配置与 HTTP 客户端；除离线命令（`init`、`check`、`guide`、`probe`、`help`）与 `serve` 外均经 HTTP 调用服务 | `Core`、`Host` |

### Core 子目录速览

| 目录 | 核心职责 |
| :--- | :--- |
| `Settings/`、`Configuration/` | `SettingsLoader` 严检 `config.yaml`；`ConfigFile` 按固定顺序只落盘非默认项；`SettingsEditor` 组装 `/api/settings` 与哈希校验；`ClientPresets`；`TacitInit` |
| `Documents/` | `PersonaText`、`WorkstreamText`、`PageText`、`ApplyTags`、`MemoryCheck`（`tacit check`，含格式、双目录死链与高置信度秘钥校验） |
| `Writing/`、`Decisions/` | `MemoryWrites`（主线原子写入与历史重放）、`CredentialCheck`（写入硬检与高置信度检查子集）、`WorkstreamEdit` / `MarkdownEdit` |
| `Search/`、`Index/` | `SearchIndex`（schema `v2-3`、`Pooling=False`、损坏自愈、`Rebuild`）、`Chunker`（Page 1-based 行号与 Raw 轮次窗口）、`MemorySearch`（独立 Pages/Raw 管道、上下文前缀、17 选 1 决策精排与卡片渲染） |
| `Transcripts/`、`Injection/` | `SessionFormats` 经 `Formats/ITranscriptFormat` 注册表分发解析；`Redaction`；`TranscriptCollector`；`TranscriptFiles`（O(1) 头尾读）；`ContextInjector` + `ManagedBlock` + `TextFile`（UTF-8 无 BOM / LF） |
| `Sync/`、`Service/`、`Models/` | `RepoSync` + `WriteJournal`（`Tacit-Op` trailer 防重放）；`MemoryReads` / `ActivityReads` / `TacitService` 与去重 `Background` 队列；`ModelClient`（429/5xx/网络短重试） |

### 新增客户端会话采集格式（5 步）
1. 在 `Core/Transcripts/Formats/` 实现 `ITranscriptFormat`（发现主会话并排除子代理、提取对话/工具意图与可选 `meta`、清洗客户端噪音）；
2. 在 `SessionFormats.cs` 注册名称与别名（`SettingsLoader` 与客户端过滤自动同步）；
3. 按需在 `Settings/ClientPresets.cs` 补充上下文文件与会话目录预设；
4. 遵守隐私与容错不变量：先经 `Redaction` 脱敏再截断，损坏行按行跳过，不写入 thinking / 工具输出 / 图片；
5. 在 `tests/TacitMemory.Core.Tests/TranscriptCaptureTests.cs` 补齐脱敏样本与边界测试。

## 2. 前端工程约定（`web/`）

- **契约与请求**：`web/openapi.json` 为 `/api/openapi.json` 快照，`bun run generate` 生成 `src/api/schema.ts`；所有请求统一经 `src/api/client.ts`（`api` / `call`）发出。
- **路由**：今天（`/ui/`、往日 `/ui/day/YYYY-MM-DD`）、记忆、设置（配置 / 外观 / 运行日志 / 关于），集中在 `src/app/router.tsx` 与 `src/lib/routes.ts`；开发模式下含 `/ui/kit` 组件画廊（构建产物不含）。
- **文案与结构词**：所有界面文案（含 `aria-label` / `placeholder` / `title`）集中在 `src/copy/`，组件不写中文硬编码。记忆文件结构词（`Must`、`Defaults`、`About me`、`Capabilities`、`Domain`、`Trigger`、`Background`、`State`、`Log` 等）保持英文原文不翻译，中文说明放旁边，确保与白盒文件一致。
- **视觉与纸面引擎**：令牌集中在 `src/styles/index.css` `@theme`，手绘组件统一由 `src/components/pen.tsx` 与 `doodles.tsx` 提供。底层纸面由原生 WebGL2 画布（`PaperCanvas.tsx`）按需渲染、静置休眠至 `0 FPS`，关闭或无 WebGL2 时无缝退回 CSS `bg-dotted`；外观偏好仅存浏览器 `localStorage`（`paper-prefs.ts`）；自运行动效限定于 `prefers-reduced-motion: no-preference`。字体全部分片自托管（WOFF2），运行时零外部域名请求。
- **开发实例与测试**：`bun run dev` 强制要求 `TACIT_SERVICE_PORT` 防止误连真实记忆，日常用 `just web-dev`（独立 `.dev/home`，服务 `18990` + Vite `5199`，`just dev-reset` 清空，局域网主机名放根目录 `.env` 的 `TACIT_DEV_HOSTS`）。Vitest 用 Node 测纯逻辑、jsdom + Testing Library 测交互；`src/test-dom-setup.ts` 补齐 popover polyfill 与简易 `<dialog>` 替身（真实模态焦点与 Esc 行为在浏览器验收）。

## 3. 测试接缝与内置措辞

所有自动化测试使用进程内替身（`ReleaseDouble`、`ModelDouble`、本地临时裸仓）与 `FixedTime`，不访问公网或真实模型：
- **`Core.Tests`**：独立临时 `TestHome` + 真实 `git`，通过 `TacitService.IdleAsync()` 与手动 `OnFileChanged` 确定性断言后台任务；
- **`Host.Tests`**：真实 `TacitHost` + `PeerClients` 验证私网来源、DNS 重绑定、设置契约、503 拒收与 `OpenApiTests` 快照；
- **`Cli.Tests`**：经 `CommandLine.RunAsync` + `CliConsole` 验证解析、帮助目录对齐与完整读写检索闭环；
- **`Benchmarks.Tests`**：校验基准语料与评测逻辑（详见 [`benchmarks.md`](benchmarks.md)）。

> **macOS 提示**：首次跑 Host/CLI 测试需添加 `127.0.0.2` 回环别名（`sudo ifconfig lo0 alias 127.0.0.2 up`）。修改 `build/*.sh` 需兼容 macOS 自带 bash 3.2。

**内置英文措辞**：托管区块引导、CLI 帮助、`AgentGuide.cs` 与决策指令统一使用英文。`MemorySearch.Instructions`（`abstainThreshold = 0.85`）与决策模型标定结果（基准用 TypeSafe `jev-latest`）绑定，改措辞后须重跑回归标定。

## 4. 易混术语速查

| 中文 | 英文 | 不用 |
| :--- | :--- | :--- |
| 原始对话 / 原始仓 | Transcripts / `raw/` | 聊天记录、日志库、trace |
| 画像 / 领域规则 | Persona / Domain rules | 人设、场景提示 |
| 主线 / 交接记录 | Workstream / Log | 项目、流水账、日报 |
| 细节页 / 页头 / 摘要 | Page / Header / Summary | 笔记、卡片、front matter |
| 适用标签前缀 | Apply tags (`{expr}`) | 环境标签、作用域码 |
| 派生索引 / 切块 / 弃答阈值 | Derived index / Chunk / Abstain threshold | 数据库、分片、最低分 |
| 托管区块 / 上下文文件 | Managed block / Context file | 注入区、系统提示、配置文件 |
| 嵌入模型 / 决策模型 / 降级 | Embedding model / Decision model / Degraded | 小模型、reranker、分类器 |
| 常驻服务 / 管理 API / 主机白名单 | Service (`tacit serve`) / API / Allowed hosts | 守护进程、MCP 服务、CORS 白名单 |
