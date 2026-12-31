# TacitContext 开发指南

记录代码里不易直接看出的模块边界、插件与前端工程约定以及测试接缝。系统设计见 [`design.md`](design.md)，配置与运维见 [`operations.md`](operations.md)，采集插件协议见 [`capture-plugins.md`](capture-plugins.md)，日常验证命令见根目录 [`AGENTS.md`](../AGENTS.md)。

## 1. 程序集边界与依赖方向

```mermaid
flowchart LR
    Agent["AI Agent"] -->|托管区块| Context["上下文文件"]
    Agent & User["用户"] -->|tacit CLI| Cli["TacitContext.Cli"]
    Agent & User -->|原生文件编辑| ContextRepo[("context/")]
    Browser["浏览器"] -->|/ui · /api| Host["TacitContext.Host"]
    Cli -->|HTTP /api| Host
    Cli -->|离线命令| Core["TacitContext.Core"]
    Host --> Core
    Core --> ContextRepo & RawRepo[("raw/")] & Db[("cache/index.db + vectors.db (raw/)")]
```

| 程序集 | 职责与可见性 | 依赖 |
| :--- | :--- | :--- |
| `TacitContext.Core` | 承载全部业务规则；类型保持 `internal`，经 `InternalsVisibleTo` 仅对 `Host`、`Cli`（`tacit`）、`Benchmarks` 与测试开放 | 无 |
| `TacitContext.Host` | 薄 HTTP 层（Kestrel、私网与同源护栏、JSON 源生成契约、OpenAPI、`/ui` 静态托管），不含业务规则，仅对 `Cli` 与测试开放 | `Core` |
| `TacitContext.Cli` | CLI 命令解析、帮助文案、`AgentGuide`、日志初始化、本机服务/托盘管理与 HTTP 客户端；除离线命令（`init`、`check`、`docs how-to-use`/`how-to-search`/`how-to-write`、`probe`、`help`）、`service`、`tray` 与 `serve` 外均经 HTTP 调用服务 | `Core`、`Host` |

- `TacitContext.Core` 检索与读取模块分工：`Search/` 仅包含 `raw/` 索引、切块与检索（`RawIndex`、`RawSearch`、`TranscriptChunker`）；`Service/ContextReads*.cs` 直接读取 `context/` 三层文件（含 `Pages` 主线归属与 `Page` 双向出链/反链聚合）并查询 `raw/` 列表与对话；`Service/TacitService.WorkstreamStatus.cs` 负责 Web 端轻量主线状态切换。

不为这三个内部程序集之间的调用另建公开门面；HTTP 契约改动后须同步刷新 `web/openapi.json` 快照。

## 2. 采集插件与前端约定

### 外部采集插件（`plugins/capture/`）
- 参考实现 `plugins/capture/{claude,omp,antigravity}.py` 必须保持纯标准库 Python 3、零第三方依赖。
- 参考插件默认粒度为 `meta(title, cwd)` + `user` + `assistant` + 仅行动类 `tool`（命令/脚本与写/改文件），在插件侧过滤子代理、`thinking`、工具输出、占位文本与只读探测。
- 新增常见客户端预设时更新 `Settings/ClientPresets.cs`，并在 `plugins/capture/test_plugins.py` 补齐脱敏夹具测试。

### 前端工程（`web/`）
- **契约与请求**：`web/openapi.json` 是 `/api/openapi.json` 快照，`bun run generate` 生成 `src/api/schema.ts`（改动后端 HTTP 契约后用 `just api-sync` 一键刷新并校验前端类型）；所有接口调用统一经 `src/api/client.ts` 与 `src/api/queries.ts`。
- **文案与结构词**：全部界面文案（含 `aria-label` / `placeholder` / `title`）集中在 `src/copy/`，组件不写硬编码中文；上下文结构词（`Persona`、`Workstreams`、`Pages`、`Raw`、`Must`、`Defaults`、`About me`、`Capabilities`、`Domain`、`Trigger`、`Background`、`Conventions`、`State`、`Log` 等）保持英文原文。
- **组件、双主题与许可证**：基于 `shadcn/ui`（`@base-ui/react`）+ Tailwind CSS v4 + `lucide-react` + `motion` / `sonner` / `@number-flow/react` / `recharts` / `react-markdown` / `remark-gfm` / `remark-math` / `katex` / `highlight.js`（客户端图标静态收纳于 `src/assets/clients/`，并在 `web/vite.config.ts` 中保留其第三方 MIT 声明），面向现代桌面浏览器并兼顾手机窄屏单栏查阅，打包依赖须通过 `web/vite.config.ts` 中 `rollup-plugin-license` 白名单校验。语义令牌集中在 `src/styles/index.css`，界面正文使用系统字体栈（数学公式按需加载 KaTeX `.woff2` 字体），`index.html` 同步初始化主题防闪白，所有动效遵循 `prefers-reduced-motion`。
- **路由懒加载与分包约束**：页面路由统一在 `src/app/route-loaders.ts` 中声明并由 `router.tsx` 按需加载、由 `AppShell.tsx` 在悬停或空闲期预加载；`web/vite.config.ts` 的 `codeSplitting.groups` 须保持基础库（`vendor-react`、`vendor-ui`、`vendor-motion`）优先级高于 `vendor-charts` 与 `vendor-markdown`，避免 Rolldown 将共享运行时吸入按需包并重新锁死首屏 `modulepreload`。
- **本地开发隔离**：`bun run dev` 强制要求 `TACIT_SERVICE_PORT` 防止误连真实上下文；日常使用 `just web-dev`（独立 `.dev/home`，服务 `18990` + Vite `5199`，`just dev-reset` 重置，额外主机名配置在根目录 `.env` 的 `TACIT_DEV_HOSTS`）。

### 托盘伴生外壳（`tray/`）
- 独立 Rust crate（包名与二进制名 `tacit-tray`，MSRV >= 1.90），`Cargo.toml` / `Cargo.lock` 收纳在 `tray/` 目录内，不建根目录 workspace。
- 严格面向公开回环 HTTP 契约（`/api/status`、`/api/shutdown`、`/api/update-check`）与 `tacit` CLI 通信，不直接读写 `cache/index.db`、`cache/vectors.db` 或 `state/capture.db`。
- Windows 资源与高 DPI：`tray/build.rs` 通过 `rc.exe` 一并嵌入应用图标与 `tray/assets/tacit-tray.manifest`（`PerMonitorV2`）并向链接器传入 `/MANIFEST:NO`，进程入口通过 `GetModuleHandleW` + `GetProcAddress` 动态调用 `SetProcessDpiAwarenessContext` 兜底；CI 与 `build/smoke.sh` 通过 `build/verify-tray-pe.py` 解析 PE Resource Directory 与 Import Directory 校验清单内嵌与零静态导入。
- 依赖与特性收口：`tray-icon` 关闭默认特性并在 Linux 仅启用纯 Rust `ksni`（复用其 `tray_icon::menu` re-export，避免拉入 GTK/AppIndicator）；`ureq` 关闭默认 TLS 特性仅做回环 HTTP；所有传递依赖须通过 `build/package.sh` 的宽松许可白名单并附带许可全文。
- 常用开发命令：`just tray-check`（`cargo fmt --check` + `cargo clippy --all-targets -- -D warnings` + `cargo test`）、`just tray-dev`（连接 `.dev/home` 18990 调试，不触碰真实 `~/.tacit`）。

## 3. 测试接缝与内置措辞

所有自动化测试使用进程内替身（`ReleaseDouble`、`ModelDouble`、本地临时裸仓）与 `FixedTime`，不访问公网或真实模型：

- **`Core.Tests`**：独立临时 `TestHome` + 真实 `git`（类级模板目录复用），通过 `TacitService.IdleAsync()` 与手动 `OnFileChanged` 确定性断言后台任务；全程序集并行运行。
- **`Subprocess.Tests`**：独立测试进程（串行）验证 `GitCli` / `TranscriptCollector` / `Subprocess` 的进程树终止、大管道防死锁与 OS 句柄零泄漏。
- **`Host.Tests`**：进程内 `TestServer`（共享 `TacitHost.ConfigureApp` 管线并注入远端/公网 `RemoteIpAddress`）验证私网来源、DNS 重绑定、设置契约、无模型检索回退与 `OpenApiTests` 快照，辅以单条真实 Kestrel 回环监听冒烟。
- **`Cli.Tests`**：经 `CommandLine.RunAsync` + `CliConsole` 验证命令解析、帮助目录反射对齐与读写检索闭环。
- **`web/`（`bun test`）**：Node 环境测纯逻辑，jsdom + Testing Library 在 `fetch` 边界模拟响应测端到端页面交互。

> **平台注意事项**：修改 `build/*.sh` 须兼容 macOS 自带 bash 3.2。

**内置英文措辞**：托管区块引导、CLI 帮助、`AgentGuide.cs` 与决策指令统一使用英文。`RawSearch` 中的决策指令（`RawInstructions`）与默认 `abstainThreshold = 0.85` 基于真实决策模型回归标定，改动措辞后须重跑 [`benchmarks.md`](benchmarks.md) 验证召回与弃答。

## 4. 内部版本与协议契约

除由 `v*` Git tag 推导的产品版本外，代码库维护以下内部版本常量，改动关联结构时须同步递增：

| 版本项 | 定义位置 | 当前值 | 递增触发条件与影响 |
| :--- | :--- | :--- | :--- |
| **派生索引 Schema** | `src/TacitContext.Core/Search/RawIndex.cs` (`SchemaVersion`) | `"4"` | 变更 `cache/index.db` 表结构、回合切块、四栏索引或 `raw_fts_vocab` 时递增；启动比对不符仅重建 `cache/index.db`（保留 `cache/vectors.db` 与 `state/capture.db`） |
| **向量缓存 Schema** | `src/TacitContext.Core/Search/RawIndex.cs` (`VectorsSchemaVersion`) | `"1"` | 变更 `cache/vectors.db` 表结构或元数据键时递增；启动比对不符仅重建 `cache/vectors.db`（保留 `cache/index.db` 与 `state/capture.db`） |
| **采集插件协议** | `src/TacitContext.Core/Transcripts/TranscriptCollector.cs` (`ProtocolVersion`) | `"1.1"` | 对 `stdin` 请求或 `stdout` NDJSON 契约做破坏性变更时递增，并同步更新 [`capture-plugins.md`](capture-plugins.md) 与 `plugins/capture/` |
| **OpenAPI 规范** | `src/TacitContext.Host/Api/TacitApi.cs` (`OpenApiVersion`) | `OpenApi3_1` | 随框架规范演进调整，HTTP 契约变更后同步刷新 `web/openapi.json` 与 `web/src/api/schema.ts` |

`state/capture.db`（`capture_marks` 与 `capture_runs` 表）、`config.yaml` 与仓库正文文件均不设独立版本号。
