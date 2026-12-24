# Changelog

All notable user-visible changes are recorded here starting from `1.0.0`. Each released version uses a `## <version> - <date>` heading (without the `v` prefix); upcoming changes live under `## Unreleased`. Entries are grouped under `Added`, `Changed`, `Removed`, `Fixed`, and `Security`, with breaking changes marked **Breaking:** and migration steps marked **Upgrade:**. Keep each entry to one user-visible change, led by a short bold title; implementation details stay out. Each version opens with a one-line jump link to its Chinese translation, followed by the English entries and the collapsed Chinese block at the end.

When a `v*` tag is pushed, the release workflow extracts the matching version section as the GitHub Release notes.

## Unreleased

> [中文说明 ↓](#zh-unreleased)

### Added
- **Optional query prefix for asymmetric embedding models (`models.embedding.queryPrefix`)**: configure a query-side prefix in `config.yaml` or the Web UI settings page (preserving trailing spaces and line breaks) for asymmetric embedding models such as `Qwen3-Embedding`, `E5-instruct`, or `harrier-oss`; document vectors remain unchanged so editing the prefix requires no reindexing.
- **`--until` filtering and total counts on `tacit raw list` (`GET /api/raw`)**: `tacit raw list` now accepts `--until` alongside `--since` to bound session time ranges, and `GET /api/raw` includes a `total` field so truncated listings report how many matching sessions exist (`Showing 20 of N sessions`).
- **Pagination footer on truncated `tacit raw show` output**: when unread lines remain after the displayed range, plain-text `raw show` appends a one-line footer showing the remaining line count and ready-to-use `#L` / `--tail` arguments (`--json` is unchanged).
- **Actionable zero-match and model-free lookup hints**: `tacit raw find` now includes a concise hint in `notes` (shown in both plain text and `--json`) when no transcripts match or the query contains no indexable keywords, pointing to `tacit raw search`, fewer keywords, or `--any`; unconfigured-model errors on `page search` / `raw search` now suggest `tacit page list --verbose` and `tacit raw find`.

### Changed
- **Default 20-session limit on `tacit raw list`**: `tacit raw list` now defaults to the 20 most recently active sessions instead of printing the entire archive (pass `--limit` to see more; `GET /api/raw` without `limit` still returns all sessions for the Web UI).
- **Clearer `tacit guide` references and `## Workstreams` scope**: `guide search` places `tacit raw search` ahead of `tacit raw find`, highlights `tacit page list --verbose` for fast model-free summaries, states when to pick each lookup mode, and notes that `raw list` titles reflect only the session opening; `guide write` documents strict YAML frontmatter keys, `persona.md` `- ` bullet and `{expr}` scope syntax, direct workstream edits for small updates, and online vs. offline command boundaries; the managed block's `## Workstreams` guidance clarifies that it lists active workstreams.

### Fixed
- **Outdated Windows `tacit.exe` executable icon**: updated the embedded CLI application icon to match the current brand icon across all resolutions (`16–256 px`).
- **Parameterless commands silently ignoring extra arguments**: `tacit guide search`, `tacit guide write`, and `tacit serve` now reject unexpected positional arguments and unknown flags with exit code 2 and empty `stdout` instead of exiting 0 (`guide search` and `guide write` print their reference below the error on `stderr`; `serve` prints compact usage without starting).

---

<a id="zh-unreleased"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **非对称嵌入查询前缀（`models.embedding.queryPrefix`）**：支持在 `config.yaml` 或 Web 设置页为 `Qwen3-Embedding`、`E5-instruct`、`harrier-oss` 等非对称嵌入模型配置可选查询侧前缀（保留末尾空格与换行）；仅作用于查询侧，修改不重算文档向量索引。
- **`tacit raw list`（`GET /api/raw`）支持 `--until` 过滤与总数返回**：`tacit raw list` 现与 `raw search` / `raw find` 一样支持 `--until` 配合 `--since` 限定会话时间区间，`GET /api/raw` 新增 `total` 字段，CLI 列表被截断时在末尾显示匹配总数（`Showing 20 of N sessions`）。
- **`tacit raw show` 截断尾部翻页提示**：当显示范围之后仍有未读行时，纯文本输出末尾追加一行翻页提示，标明剩余行数及可直接使用的 `#L` / `--tail` 参数（`--json` 输出不变）。
- **0 命中与无模型降级提示**：`tacit raw find` 无命中或查询无可索引词时在 `notes`（纯文本与 `--json` 均可见）附简洁引导，提示改用 `tacit raw search`、精简关键词或 `--any`；未配置模型导致 `page search` / `raw search` 不可用时，报错同步提示可改用免模型的 `tacit page list --verbose` 或 `tacit raw find`。

### 变更
- **`tacit raw list` 默认限制为 20 条**：避免未传 `--limit` 时一次性输出全部历史会话撑满上下文（传入 `--limit` 可查看更多；`GET /api/raw` 不传 `limit` 仍返回全量供 Web 界面筛选）。
- **精修 `tacit guide` 参考卡与托管区块 `## Workstreams` 说明**：`guide search` 将 `tacit raw search` 置于 `tacit raw find` 之前，突出 `tacit page list --verbose` 的免模型摘要扫视能力，点明各检索入口适用情景及 `raw list` 标题可能随话题漂移的边界；`guide write` 补齐严格的 YAML frontmatter 键约束、`persona.md` `- ` 列表项与 `{expr}` 作用域语法、主线局部直接编辑建议以及在线/离线边界；托管区块的 `## Workstreams` 引导语标明仅列活跃主线。

### 修复
- **Windows 版 `tacit.exe` 仍显示旧版图标**：同步更新内嵌 CLI 图标资源为当前新版品牌图标（覆盖 `16–256 px` 全档尺寸）。
- **零参数命令静默忽略多余参数**：`tacit guide search`、`tacit guide write` 与 `tacit serve` 收到多余位置参数或未知 flag 时改为返回退出码 2 且 `stdout` 为空，不再静默返回 0（`guide search` / `guide write` 在 `stderr` 报错后附带对应参考卡；`serve` 输出紧凑用法卡且不启动服务）。

</details>

## 2.3.2 - 2026-12-24

> [中文说明 ↓](#zh-232)

### Added
- **CLI usage-error self-healing**: unknown top-level commands or flags now print the root command overview, and missing arguments, unrecognized flags, or invalid options on a known command print its compact `Usage`, `Arguments`, and `Options` directly on `stderr`, enabling immediate correction without an extra `--help` round-trip.

### Changed
- **Split `tacit guide` into `tacit guide search` and `tacit guide write`**: `guide` is now a command group with two concise offline references covering search/filtering contracts and writing/validation boundaries; running bare `tacit guide` exits with code 2 and lists both subcommands.
- **Leaner client managed blocks**: removed inline `page`/`raw`/`ws` query commands and partial flag hints from the resident `## Context` section so agents consult `tacit guide search` and `tacit guide write` on demand while keeping direct `Domains` and `Workstreams` entries; simplified the opening marker to `<!-- tacit:begin managed by TacitContext; do not edit here -->` (existing blocks update in place automatically).

---

<a id="zh-232"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **CLI 用法报错自愈**：输入未知顶层命令或选项时直接附带根命令目录，已知命令缺少参数、传入未知 flag 或非法选项值时直接在 `stderr` 输出紧凑的 `Usage`、`Arguments` 与 `Options`，无需额外运行 `--help` 即可直接修正调用。

### 变更
- **将 `tacit guide` 拆分为 `tacit guide search` 与 `tacit guide write`**：`guide` 升级为标准命令组，分别提供精炼的离线检索契约卡与写入校验参考卡；直接运行裸 `tacit guide` 返回退出码 2 并列出两个子命令。
- **精简客户端托管区块**：移除常驻 `## Context` 小节中的内联读写命令与局部参数提示，改由 4 条简洁原则按需引导至 `tacit guide search` 与 `tacit guide write`，同时保留 `Domains` 与 `Workstreams` 单行直达入口；顶部标记简化为 `<!-- tacit:begin managed by TacitContext; do not edit here -->`（已有托管区块自动原地更新）。

</details>

## 2.3.1 - 2026-12-23

> [中文说明 ↓](#zh-231)

### Fixed
- **3D overview starfield crash on load**: pinned the 3D graph dependency away from an upstream regression (`e.resetCountdown is not a function`) that caused the Web UI overview page to crash whenever nodes were rendered or switched back to the constellation layout.

---

<a id="zh-231"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 修复
- **3D 概览星图加载崩溃**：锁定 3D 图谱依赖至稳定版本，修复上游回归错误（`e.resetCountdown is not a function`）导致 Web 界面概览页在渲染节点或切回星图布局时崩溃的问题。

</details>

## 2.3.0 - 2026-12-23

> [中文说明 ↓](#zh-230)

### Added
- **Dedicated lexical lookup `tacit raw find` (`POST /api/raw/find`)**: added a zero-model full-text lookup for captured transcripts that matches all space-separated terms in the same chunk by default (with closed `"quoted phrases"`, adjacent matching for 3+ character CJK runs, and `--any` for OR), sorts newest sessions first (`--sort relevance` for BM25, default limit 10), prefers dialogue-body matches over title-only chunks within a session, and focuses excerpts on multi-term overlap windows or folded tool placeholders.

### Changed
- **Stronger page-to-workstream linking guidance**: updated the client managed block and `tacit guide` to prompt agents to link newly created or updated pages via `[[slug]]` from related pages and persistent sections of related workstreams (`Background`, `State`, or `## References`).

### Removed
- **Removed `tacit raw search --fast` and the `fast` field on `POST /api/raw/search`**: zero-model lexical lookups now use `tacit raw find` (`POST /api/raw/find`); client managed blocks and built-in guidance update automatically with no manual config changes required.

### Fixed
- **Subprocess handle leak in `tacit serve`**: background Git syncs and capture plugin scans now release their standard stream handles immediately on exit, error, timeout, or cancellation, preventing handle growth on Windows and orphan pipe descriptors on macOS/Linux during long-running sessions, and ensuring plugin timeouts still trigger when a stalled plugin stops reading large `stdin` payloads.

---

<a id="zh-230"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **独立词法查找命令 `tacit raw find`（`POST /api/raw/find`）**：新增零模型全文检索入口，默认要求空白分隔的多个词在同一切块内同时命中（支持成对 `"双引号短语"`、3 字以上中文相邻短语及 `--any` 切换任一词命中），默认按最近活跃时间倒序返回 10 条（`--sort relevance` 切换 BM25 相关性排序），同会话优先选取对话正文实际命中的切块，并在多词或仅命中工具摘要时自动聚焦最佳覆盖窗口或折叠工具占位符。

### 变更
- **强化页面与主线关联引导**：更新客户端托管区块与 `tacit guide`，引导 Agent 在新建或更新页面后顺手将 `[[slug]]` 链接到相关页面与对应主线的持久小节（`Background`、`State` 或 `## References`）。

### 移除
- **移除 `tacit raw search --fast` 与 `POST /api/raw/search` 的 `fast` 字段**：零模型词法查找改由 `tacit raw find`（`POST /api/raw/find`）承担，托管区块与内置引导会自动切换，无需手动修改配置。

### 修复
- **常驻服务子进程句柄泄露**：`tacit serve` 执行后台 Git 同步与采集插件扫描后立即释放标准流句柄，修复长期运行后 Windows 进程句柄数与 macOS/Linux 孤立管道描述符持续堆积的问题，并避免插件卡死在大量 `stdin` 写入时跳过超时中止。

</details>

## 2.2.0 - 2026-12-16

> [中文说明 ↓](#zh-220)

### Added
- **Read-only context graph API**: added `GET /api/graph`, returning pages, workstreams, and indexed raw sessions for the overview graph.
- **Web UI 2.0**: rebuilt the light/dark console with a GPU-batched 3D particle starfield overview (with a motion toggle, off by default), redesigned `Persona`, `Workstreams`, `Pages`, and `Raw` views with multi-select filters, grouped tool calls, and single-session deletion, a unified Bento `Settings` page, and refreshed brand, PWA, and full-color client icons.
- **`tacit page show <slug>`**: prints a page's Markdown body without frontmatter and accepts `slug`, `slug.md`, or `pages/slug.md`; `--json` returns the original page document.

### Changed
- **Leaner `tacit page list` and `tacit ws show`**: `page list` prints compact `path  date  title` rows by default and accepts `--verbose` for line counts and summaries; `ws show` strips frontmatter and omits a `## References` section that only repeats wikilinks while keeping the resolved referenced-pages list.
- **Updated agent guidance**: the managed block now names `tacit page show <slug>` and `tacit raw show <id>[#Lfrom-to]`; `tacit guide` and `tacit help` cover the new and updated commands.

### Removed
- **Breaking: removed `clients[].sessionsDir` and upgraded Capture Plugin Protocol to v1.1**. `sessionsDir` is gone from `config.yaml`, client presets, the Settings HTTP API / OpenAPI contract, the Web UI client form, and capture plugin `stdin` payloads; source discovery belongs to each plugin, and the `stdin` `version` field is now the string `"1.1"`. Reference plugins (`claude.py`, `omp.py`, `antigravity.py`) default to each client's standard sessions folder and accept `--sessions-dir <path>`. **Upgrade:** remove `sessionsDir` entries from `config.yaml` and refresh locally copied reference plugins; unknown config keys fail validation.
- **Breaking: removed `/api/activity` endpoints**: `GET /api/activity/days` and `GET /api/activity/{date}` are replaced by `GET /api/graph`.
- **Breaking: legacy Web routes**: `/about` and `/settings/logs` were removed; both areas now live in the unified `/settings` page.

### Fixed
- **Settings unsaved-changes guard**: leaving Settings through the top navigation now opens a confirmation dialog instead of discarding edits.
- **Unknown workstream status**: workstreams with a `status` outside `active`, `paused`, or `done` now show an "unknown status" badge in the Web UI; choosing a status fixes the file.

---

<a id="zh-220"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **只读上下文图 API**：新增 `GET /api/graph`，为概览图返回页面、主线与已索引的原始会话数据。
- **Web UI 2.0**：重建浅色 / 深色控制台，新增 GPU 合批 3D 粒子星海概览（带动效开关，默认关闭）、重新设计的 `Persona` / `Workstreams` / `Pages` / `Raw` 视图（多选筛选、连续工具调用折叠、单会话删除）、统一的 Bento `Settings` 页，以及新版品牌、PWA 与全彩客户端图标。
- **新增 `tacit page show <slug>`**：打印页面 Markdown 正文（不含 frontmatter），接受 `slug`、`slug.md` 或 `pages/slug.md`；`--json` 返回原始页面文档。

### 变更
- **精简 `tacit page list` 与 `tacit ws show`**：`page list` 默认输出紧凑的 `路径  日期  标题` 行，并新增 `--verbose` 恢复行数与摘要；`ws show` 去掉 frontmatter，并省略只重复 wikilink 的 `## References` 小节，同时保留末尾展开的引用页摘要列表。
- **同步 Agent 提示与帮助**：客户端托管区块补上 `tacit page show <slug>` 与 `tacit raw show <id>[#Lfrom-to]`，`tacit guide` 与 `tacit help` 同步新命令与选项。

### 移除
- **破坏性变更：移除 `clients[].sessionsDir` 并将采集插件协议升级至 v1.1**。`sessionsDir` 已从 `config.yaml`、内置客户端预设、设置 HTTP 接口 / OpenAPI 契约、Web 客户端表单与插件 `stdin` 请求体中移除；数据源发现完全交由插件决定，`stdin` 中的 `version` 字段升级为字符串 `"1.1"`。三份参考插件（`claude.py`、`omp.py`、`antigravity.py`）默认使用各自客户端的标准会话目录，并提供 `--sessions-dir <路径>` 覆盖参数。**升级：** 删除 `config.yaml` 中的 `sessionsDir` 键，并同步更新本地复制的参考插件；配置中的未知键会导致校验失败。
- **破坏性变更：移除 `/api/activity` 端点**：`GET /api/activity/days` 与 `GET /api/activity/{date}` 由 `GET /api/graph` 取代。
- **破坏性变更：旧 Web 路由**：移除 `/about` 与 `/settings/logs`，两者已并入统一的 `/settings` 页面。

### 修复
- **设置页离开前提示未保存更改**：设置页存在未保存修改时，通过顶部导航离开会弹出确认框，不再静默丢弃修改。
- **显示未知的 Workstream 状态**：frontmatter 中的 `status` 不是 `active`、`paused`、`done` 的主线，在 Web 界面显示“未知状态”徽标，选择任一状态即可修正文件。

</details>

## 2.1.1 - 2026-12-14

> [中文说明 ↓](#zh-211)

### Changed
- **Faster CLI cold start**: release binaries ship ReadyToRun-precompiled without single-file decompression overhead, cutting typical CLI invocation latency by ~5x on macOS (`tacit status` and `tacit ws list` drop from ~180–190 ms to ~35–37 ms) with similar reductions on Windows and Linux.
- **No proxy lookup for loopback CLI requests**: `tacit` calls to `127.0.0.1` now bypass system proxy detection, removing extra Windows registry/WinINet startup latency when a system proxy is configured.

---

<a id="zh-211"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 变更
- **大幅缩短 CLI 冷启动耗时**：发行版二进制默认启用 ReadyToRun 预编译并关闭单文件启动期解压，macOS 上 `tacit status` 与 `tacit ws list` 等典型调用由 ~180–190 ms 降至 ~35–37 ms（约 5 倍），Windows 与 Linux 同步受益。
- **本地回环请求跳过系统代理探测**：`tacit` 调用 `127.0.0.1` 本地服务时不再触发系统代理查询，消除 Windows 启用系统代理时的额外启动延迟。

</details>

## 2.1.0 - 2026-12-14

> [中文说明 ↓](#zh-210)

### Added
- **Upgraded `tacit raw search`, `list`, and `show`**: added metadata pre-filters (`--machine`, `--client`, `--cwd`, `--since`, `--until`), zero-model `--fast` full-text search, and local-date temporal-preference ranking to `raw search`, backed by role-split transcript chunking (pure dialogue embeddings, bounded deduplicated tool clues in FTS5, folded `[N tools]` excerpts). `raw list` adds `--cwd` and `--since`; `raw show` renders clean Markdown dialogue with folded consecutive tools (`--tools` expands), `--to`, and `--tail`.
- **Raw maintenance commands**: `tacit raw scan` adds `--client`, `--rescan` (re-parses source sessions in place without deleting older archives), and per-client error reporting; added machine-scoped `tacit raw clear [<id>] [--client <name>] --yes` (`POST /api/raw/clear`) with safe Git deletion commits and cursor retention on single-session clears.
- **Contextual Pages search and referenced pages**: Pages search indexes `title` + `summary` context prefixes and returns compact cards with 1-based line ranges (`pages/<slug>.md#L<from>-<to>`) and valid `Links:`; `tacit ws show` and `GET /api/workstreams/{name}` append summaries of all `[[slug]]` pages referenced in the body.
- **CLI ergonomics, `tacit restart`, and stronger `tacit check`**: added `tacit restart` to reload `config.yaml` in place and wait for apply or rollback; standardized `--json` across all commands except `init`, `serve`, `guide`, and `help`; expanded `tacit status` and tightened root help and managed-block/guide search instructions; `tacit check` now validates 3-key page headers, non-empty bodies, `[[slug]]` dead links across `pages/` and `workstreams/`, and high-confidence secrets.
- **Rebuilt light/dark desktop Web console**: replaced the WebGL2 paper interface, bundled fonts, and standalone Web search page with a desktop-first console built on `shadcn/ui` (Base UI) and Tailwind CSS v4 supporting Light / Dark / System themes. Fixed 7-view navigation (`Overview`, `Persona`, `Workstreams`, `Pages`, `Raw`, `Settings` with Config & Logs, and `About`) provides instant local filtering, workstream status switching, live model probing, configuration editing, log viewing, and sync/reindex/capture/clear/restart actions.

### Changed
- **Breaking: renamed to TacitContext and `context/` repository**: renamed the project to **TacitContext** (CLI binary remains `tacit`), the curated context repository from `memory/` to `context/`, and the config key from `memory.path` to `context.path`. **Upgrade:** rename `~/.tacit/memory` to `~/.tacit/context` and update `config.yaml`.
- **Breaking: evergreen 3-key Pages and native file editing**: narrowed `pages/<slug>.md` frontmatter to `title` (required single-line), `summary` (required single-line), and `updated` (`YYYY-MM-DD`), with a non-empty body enforced by `tacit check`. Removed `tacit page new`, `update`, `corroborate`, `supersede`, `history`, and `get`, their HTTP endpoints, write-time duplicate gating, and auxiliary model gating on workstream writes (`POST /api/workstreams`, `PUT /api/workstreams/{name}`). Agents edit `pages/<slug>.md` directly and validate with `tacit check`; the file watcher reindexes, embeds, commits, and pushes automatically.
- **Breaking: independent Pages and Raw search pipelines**: removed mixed-pool `tacit search` and `POST /api/search`; added symmetric `tacit page search <query> [--limit N] [--json]` (`POST /api/pages/search`) and `tacit raw search <query> [filters] [--fast] [--limit N] [--json]` (`POST /api/raw/search`). `tacit page list` and `GET /api/pages` sort by `updated` descending with line counts, summaries, and `--limit` / `?limit=`.
- **Breaking: pluginized transcript capture (`clients[].capture`)**: removed built-in client transcript parsers and `clients[].format`; replaced with Capture Plugin Protocol v1 (`clients[].capture` command array and optional `sessionsDir`), zero-dependency Python 3 reference plugins (`claude.py`, `omp.py`, `antigravity.py`), and [`docs/capture-plugins.md`](docs/capture-plugins.md). Capture watermarks moved to `state/capture.db`, untouched by `tacit reindex`.

### Removed
- **Breaking: removed v1 legacy compatibility**: dropped retired v1 write-journal replay branches, legacy commit-history parsing, and v1 directory layout checks.

---

<a id="zh-210"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **`tacit raw search` / `list` / `show` 升级**：`raw search` 新增元数据前置过滤（`--machine`、`--client`、`--cwd`、`--since`、`--until`）、零模型 `--fast` 纯词法快搜与本地日期时序偏好精排，底层按角色拆分切块（向量仅编码纯对话、FTS5 轻附去重工具线索、展示折叠连续 `[N tools]`）；`raw list` 支持 `--cwd` / `--since`；`raw show` 渲染干净 Markdown 对话、默认折叠连续工具（`--tools` 展开）并支持 `--to` / `--tail`。
- **Raw 维护命令补齐**：`tacit raw scan` 新增 `--client`、`--rescan`（原位重解析源会话且不删除老档）与按客户端错误明细；新增限定本机的 `tacit raw clear [<id>] [--client <name>] --yes`（`POST /api/raw/clear`），安全提交 Git 删除变更并在单删时保留 `cursor` 防复活。
- **Pages 上下文检索与引用页联动**：Pages 检索自动拼接 `title` + `summary` 上下文前缀，命中卡片附原文件行号（`pages/<slug>.md#L<from>-<to>`）与有效 `Links:`；`tacit ws show` 与 `GET /api/workstreams/{name}` 自动展开正文引用的 `[[slug]]` 页面摘要。
- **统一 CLI 体验、`tacit restart` 与更强的 `tacit check`**：新增 `tacit restart` 原地重载 `config.yaml` 并等待生效或回滚；除 `init`、`serve`、`guide`、`help` 外全部命令统一支持 `--json`；丰富 `tacit status` 诊断输出并精修根帮助、托管区块与 `tacit guide` 检索/写入引导；`tacit check` 校验三键页头、空正文、双目录 `[[slug]]` 死链与高置信度秘钥。
- **轻量化双主题 Web 控制台重建**：移除旧版 WebGL2 纸面界面、本地字体包与独立 Web 搜索页，基于 `shadcn/ui`（Base UI）与 Tailwind CSS v4 重建支持浅色 / 深色 / 跟随系统的桌面优先控制台。固定 7 页导航（`Overview`、`Persona`、`Workstreams`、`Pages`、`Raw`、`Settings` 配置与日志、`About`）支持本地即时过滤、主线状态切换、模型直测、配置编辑、日志查看及同步、重建索引、采集、清理与重启操作。

### 变更
- **破坏性变更：更名为 TacitContext 与 `context/` 仓库**：项目更名为 **TacitContext**（命令行名仍为 `tacit`），主提炼仓目录由 `memory/` 更名为 `context/`，配置键由 `memory.path` 改为 `context.path`。**升级：** 将 `~/.tacit/memory` 重命名为 `~/.tacit/context` 并同步更新 `config.yaml`。
- **破坏性变更：常青三键 Pages 与原生文件编辑**：`pages/<slug>.md` 页头收敛为 `title`（必填单行）、`summary`（必填单行）与 `updated`（`YYYY-MM-DD`），`tacit check` 强制正文非空。移除 `tacit page new` / `update` / `corroborate` / `supersede` / `history` / `get`、对应 HTTP 端点、写前查重守门员，以及主线写入（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）的辅助模型门控。Agent 直接编辑 `pages/<slug>.md` 并跑 `tacit check`，后台文件监听自动刷新索引、补向量、提交并推送。
- **破坏性变更：独立 Pages / Raw 检索双管道**：移除混池 `tacit search` 与 `POST /api/search`，新增对称入口 `tacit page search <query> [--limit N] [--json]`（`POST /api/pages/search`）与 `tacit raw search <query> [filters] [--fast] [--limit N] [--json]`（`POST /api/raw/search`）；`tacit page list` 与 `GET /api/pages` 按 `updated` 降序输出行数与摘要，并支持 `--limit` / `?limit=`。
- **破坏性变更：原始对话插件化采集（`clients[].capture`）**：移除核心内置客户端解析器与 `clients[].format`，改为 Capture Plugin Protocol v1（`clients[].capture` 命令数组与可选 `sessionsDir`）、仓库 `plugins/capture/` 下的零依赖 Python 3 参考插件（`claude.py`、`omp.py`、`antigravity.py`）与 [`docs/capture-plugins.md`](docs/capture-plugins.md)；采集水位线迁至独立 `state/capture.db`（`tacit reindex` 不触碰）。

### 移除
- **破坏性变更：清零 v1 历史兼容**：移除已退役的 v1 写入回放分支、历史提交兼容解析与旧目录结构检查。

</details>

## 2.0.1 - 2026-12-12

> [中文说明 ↓](#zh-201)

### Changed
- **Breaking: single-command read-only Persona CLI**: replaced `tacit rules` (`list`, `show`, `add`, `--all`) and `tacit review` (`list`, `approve`, `reject`) with `tacit persona <domain> [--client <name>]`.
- **Breaking: retired `candidates.md` approval flow and Persona duplicate gate**: removed `candidates.md` staging/review, Persona rule duplicate checking (keeping the one-step duplicate gate for `page new`), `/api/rules*` and `/api/candidates*` endpoints, candidate counts in `GET /api/status` and `GET /api/activity/{date}`, and the Today sticky-note review board; domain filtering moved to `GET /api/persona/{domain}` (the raw file remains at `GET /api/persona`).
- **Breaking: simplified Workstream CLI and HTTP write API**: replaced `tacit ws set`, `tacit ws log`, and `tacit ws status` with `tacit ws new <name> --summary ...` and `tacit ws update <name> [--status ...] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log ...]` (single atomic commit, refusing overwrites and missing targets). Removed `--status` filtering from `tacit ws list` and `GET /api/workstreams` (now grouped `active` → `paused` → `done`), and collapsed `/section`, `/log`, `/status` into `POST /api/workstreams` and `PUT /api/workstreams/{name}`.
- **Direct file editing for `persona.md` and custom workstream sections**: agents edit `persona.md` directly after user confirmation (and may edit `workstreams/<name>.md` for custom sections), validate with `tacit check`, and rely on the file watcher to refresh managed blocks, commit, and push. Offline `tacit guide` prints the resolved `memory/` root with relative layer paths.
- **Workstream `## Log` cap reduced to 4**: rolling `## Log` retention decreased from 10 to 4 entries (older entries stay in Git history).
- **Upgrade compatibility**: `tacit init` no longer creates `candidates.md` or writes `/candidates.md merge=union` to `memory/.gitattributes`; `tacit check` ignores leftover `candidates.md`; conflict replay skips retired `rule-add`/`review-*` entries while still replaying legacy `ws-set`/`ws-log`/`ws-status` entries; Today activity renders historical `persona: add rule` and `ws: set/log/status` commits.

---

<a id="zh-201"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 变更
- **破坏性变更：收敛为单层只读 Persona CLI**：以 `tacit persona <domain> [--client <name>]` 替代 `tacit rules`（`list` / `show` / `add` / `--all`）与 `tacit review`（`list` / `approve` / `reject`）。
- **破坏性变更：退役 `candidates.md` 候选审批流与 Persona 规则查重**：移除 `candidates.md` 暂存与审批流程、Persona 规则查重守门员（保留 `page new` 单步查重）、`/api/rules*` 与 `/api/candidates*` HTTP 端点、`GET /api/status` 与 `GET /api/activity/{date}` 中的候选字段，以及今日页待审便利贴板；领域过滤查询迁至 `GET /api/persona/{domain}`（原文读取保留 `GET /api/persona`）。
- **破坏性变更：主线 CLI 与写入 API 极简化**：以 `tacit ws new <name> --summary ...` 与 `tacit ws update <name> [--status ...] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log ...]` 替代 `tacit ws set`、`tacit ws log` 与 `tacit ws status`（多字段单次原子提交，拒绝覆盖已有主线或向不存在主线误建）；移除 `tacit ws list` 与 `GET /api/workstreams` 的 `status` 过滤（按 `active` → `paused` → `done` 分组返回全部主线）；`/section`、`/log`、`/status` 收拢为 `POST /api/workstreams` 与 `PUT /api/workstreams/{name}`。
- **`persona.md` 与主线自定义节直接编辑**：Agent 经用户确认后直接编辑 `persona.md`（维护自定义小节时可直接编辑 `workstreams/<name>.md`），配合 `tacit check` 校验与文件监听自动刷新托管区块、提交与推送；离线 `tacit guide` 输出本机 `memory/` 根目录绝对路径与相对层级路径。
- **主线 `## Log` 上限收紧至 4 条**：滚动保留条数由 10 条降为 4 条，更早记录留存于 Git 历史。
- **旧仓库平滑兼容**：`tacit init` 不再创建 `candidates.md` 或写入 `/candidates.md merge=union`；`tacit check` 忽略旧仓库残留的 `candidates.md`；冲突重放跳过已退役的 `rule-add` / `review-*` 记录并继续重放旧 `ws-set` / `ws-log` / `ws-status` 记录；今日页活动流继续渲染历史 `persona: add rule` 与 `ws: set/log/status` 提交。

</details>

## 2.0.0 - 2026-12-10

> [中文说明 ↓](#zh-200)

Major v2 release built around a person-centered, dual-repo white-box memory architecture, a pure CLI workflow, single-shot decision-gated retrieval, automatic transcript capture, and a rebuilt paper-desk Web UI.

### Added
- **Dual-repo four-layer memory**: split curated Markdown (`memory/`: Persona, Workstreams, flat Pages) and redacted session transcripts (`raw/`) into two independent private Git repositories, organizing memory around the user and ongoing efforts across general and developer agents.
- **One-step write gatekeeper and secret blocking**: new pages and rules run a single duplicate check before writing while blocking suspected secrets; active sessions retain full control over updating, corroborating, or superseding existing entries.
- **Automatic multi-client transcript capture**: background capture for Claude Code, Oh My Pi (`omp`), and Antigravity (`agy`), extracting native session titles and single-line tool intents while filtering subagent logs and noise and redacting credentials.
- **Rebuilt paper-desk Web UI**: redesigned into Today (18-week heatmap, daylight activity ruler, one-click candidate approval), Memory (Persona, Workstreams, Pages, Transcript Reader, Dual-Layer Search), and Settings, with a new folded-paper app icon, self-hosted fonts, and a configurable WebGL2 tactile paper engine (`/ui/settings/appearance`).
- **Four-target prebuilt packages**: added native `linux-arm64` releases alongside `osx-arm64`, `win-x64`, and `linux-x64`, with automated Homebrew and Scoop updates.

### Changed
- **Breaking: pure CLI with managed context blocks**: replaced the local HTTP MCP server and client Skill symlinks with a noun-verb `tacit` CLI (`search`, `page`, `ws`, `rules`, `review`, `raw`, `guide`) and filtered `<!-- tacit:begin ... -->` context blocks supporting `{machine,client|client}` scoping.
- **Breaking: two-layer hybrid retrieval without a reranker**: removed `models.reranker`; searches fuse Pages (with `supersedes` and `[[slug]]` graph expansion) and Transcripts into up to 16 full chunks scored alongside `none` in one decision-model call (default `abstainThreshold = 0.85`).
- **Breaking: out-of-the-box private-network setup**: removed login passwords, built-in zip/WebDAV backups, and external prompt overrides. The service listens on all interfaces for loopback and private-network peers only (LAN / Tailscale), starts cleanly before models are configured, and supports inline model probing and in-process restart from Web Settings.
- **Rate-limit-free update checks**: resolved the latest release on the server via GitHub's `releases/latest` redirect with a 5-hour cache instead of unauthenticated per-browser GitHub API requests.
- **Breaking: upgrading from v1**: v2 changes repository layout, `config.yaml`, and client integration; migrate existing data to the v2 layout and verify with `tacit check`.

---

<a id="zh-200"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

v2 架构级大版本发布：围绕人本身重构为双 Git 仓白盒记忆、纯 CLI 与托管区块、单次决策门控的双层检索、多端原始对话自动采集，以及全新纸面书桌 Web 界面。

### 新增
- **双仓四层记忆**：将长期提炼记忆（`memory/`：画像、主线、扁平细节页）与脱敏原始对话（`raw/`）拆分为两个独立私有 Git 仓库，围绕人本身及各类持续事务组织记忆，兼容通用个人 Agent 与开发类客户端。
- **1 步写前查重与凭据硬拦截**：新建细节页与规则前执行一次查重检查并拦截疑似凭据，合并、印证或替代的决定权保留在当前会话。
- **多端原始对话自动采集**：后台自动采集 Claude Code、Oh My Pi（`omp`）与 Antigravity（`agy`），提取原生会话标题与单行工具意图摘要，过滤子代理日志与噪音并强制脱敏。
- **全新纸面书桌 Web 界面**：重构为「今天（18 周热力图、日光活动尺、待确认候选一键拍板）」「记忆（画像、主线、细节页、原始对话阅读器、双层检索）」「设置」三页，启用全新折角纸页产品图标、本地字体与可配置的原生 WebGL2 纸面质感引擎（`/ui/settings/appearance`）。
- **四架构预编译发布**：新增原生 `linux-arm64` 发行包（与 `osx-arm64`、`win-x64`、`linux-x64` 并列），正式发版自动更新 Homebrew tap 与 Scoop bucket。

### 变更
- **破坏性变更：纯 CLI 与托管上下文区块**：移除本地 HTTP MCP 服务端与客户端 Skill 链接，改为名词-动词式 `tacit` CLI（`search`、`page`、`ws`、`rules`、`review`、`raw`、`guide`）与支持 `{machine,client|client}` 过滤的 `<!-- tacit:begin ... -->` 托管区块。
- **破坏性变更：移除 Reranker，改用双层混合检索**：移除 `models.reranker`；检索将细节页（含 `supersedes` 与 `[[slug]]` 图扩展）与原始对话融合为至多 16 条完整切块，与 `none` 一起交给决策模型单次打分（默认 `abstainThreshold = 0.85`）。
- **破坏性变更：私网开箱即用配置**：移除登录密码、内置 zip/WebDAV 备份与外部提示词覆盖；服务监听全地址并仅放行本机与私网来源（局域网 / Tailscale），支持模型留空启动、网页模型直测与进程内重启。
- **更新检查不再触发 GitHub API 限流**：改由服务端读取 GitHub `releases/latest` 跳转获取最新版本并在内存缓存 5 小时，不再由各浏览器直连未鉴权 GitHub API。
- **破坏性变更：从 v1 升级**：v2 对记忆仓库结构、`config.yaml` 与客户端接入方式有破坏性改动，升级时需迁移至 v2 目录布局并用 `tacit check` 完成验收。

</details>

## 1.1.0 - 2026-11-22

> [中文说明 ↓](#zh-110)

### Added
- **Explicit page evolution (`supersedes`) and 1-hop graph recall**: detail pages support an optional `supersedes` header field via `write_page` (`create` / `update_header`) with cycle checks and consolidation format validation. Superseded pages are treated as overturned in retrieval and workstream briefs, and `recall` performs bounded 1-hop expansion along `supersedes` and `related` links while surfacing status headers (`overturned -> <replacement>`) and concise `Links:` hints.
- **Transparent Recall Trace and page evolution UI**: Recall Trace displays graph-expansion badges, overturned states, raw vs. adjusted final scores, and adaptive cutoff fates (`BelowRelativeFloor`, `BeyondActivityCap`); detail page views show `Superseded by`, `Supersedes`, and `Related` links alongside an overturned badge.
- **Expanded 92-query benchmark suite**: added `current-state`, `activity-vs-page`, and `graph-hop` stress queries and `supersedes` chains, raising 92-query `Qwen3-0.6B` reference results from 94.7% → 100.0% Recall@5, 0.885 → 0.967 MRR, and 0% → 52.9% negative abstention.

### Changed
- **Ranking favors current decisions and detail pages**: active replacements rank ahead of overturned decisions (even on legacy-phrased queries) without hiding historical rationale when queried directly. General searches prioritize detail pages over older single-line activities with gentle recency decay on activities only; explicit `kind=activities` searches remain unaffected.
- **Two-layer adaptive gating**: raised the default `retrieval.minRerankScore` floor from `0.001` to `0.20` and added adaptive `topK` truncation (relative-to-best score cutoff and activity slot caps in general searches) so focused queries stay concise and out-of-corpus queries abstain cleanly.

---

<a id="zh-110"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **显式页面演进（`supersedes`）与 1-hop 图扩展检索**：细节页新增可选 `supersedes` 页头字段，`write_page`（`create` / `update_header`）支持写入并校验存在性与无环约束，整理报告自动检查失效或成环引用；被取代的页面在检索与主线简报中视为已推翻，`recall` 沿 `supersedes` 与 `related` 执行有界 1-hop 扩展，并标注状态（`overturned -> <替代页>`）与精简 `Links:` 提示。
- **透明检索追踪与演进浏览界面**：Web 检索追踪新增图扩展来源徽标、已推翻标注、原始重排分与最终分对照及新增截断去向；细节页新增「被以下页面取代」「取代的页面」「相关页面」链接与已推翻徽标。
- **92 条查询基准扩展**：扩充现状、活动与页面竞争及跨页关联压力查询并在内置语料中接入 `supersedes` 链，本地 `Qwen3-0.6B` 组合实测 Recall@5 由 94.7% 升至 100.0%，MRR 由 0.885 升至 0.967，负例拒答率由 0% 升至 52.9%。

### 变更
- **现行决定与细节页优先排序**：活跃替代页在现状提问与旧术语查询中自动排在已推翻旧页之前，直接追问历史原因时旧页仍可完整召回；通用检索中细节页优先于单行活动，仅对活动施加温和时间衰减，显式 `kind=activities` 检索不受影响。
- **两层自适应门控**：`retrieval.minRerankScore` 默认值由 `0.001` 提高至 `0.20`，并引入相对最佳分截断与通用检索活动槽位上限，减少无关尾项与低分误召回。

</details>

## 1.0.1 - 2026-11-22

> [中文说明 ↓](#zh-101)

### Added
- **Automated package manager releases**: update Homebrew tap and Scoop bucket on stable tags.
- **Retrieval and performance benchmarks**: in-repo benchmark harness (`recall` and `perf`) with a 38-page / 78-query built-in corpus and benchmark guide (`docs/benchmarks.md`).
- **Documentation**: updated README and upgrade guides covering Homebrew/Scoop installation, auxiliary model setups, and benchmark reference numbers.

### Changed
- **Faster local vector search and indexing**: streamed zero-copy vector scanning with SIMD cosine distance, bounded top-K selection, and batched full-index sync cut 10,000-unit vector search latency by ~4x (to ~7.7 ms P50) and per-query allocations from ~46 MB to ~33 KB.

---

<a id="zh-101"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

### 新增
- **自动更新包管理器渠道**：正式版 tag 发布时自动更新 Homebrew tap 与 Scoop bucket。
- **检索与性能基准套件**：新增仓库内基准工具（`recall` 与 `perf`）、内置 38 页 / 78 查询脱敏语料与基准指南（`docs/benchmarks.md`）。
- **文档完善**：补充 Homebrew / Scoop 安装与升级说明、辅助模型推荐方案及性能基准参考数据。

### 变更
- **本地向量检索与索引同步提速**：改用零拷贝流式向量扫描、SIMD 余弦距离、有界 Top-K 选择与批量事务同步；在 10,000 单元规模下，向量检索 P50 耗时降低约 4 倍（至 ~7.7 ms），单次查询内存分配由 ~46 MB 降至 ~33 KB。

</details>

## 1.0.0 - 2026-11-21

> [中文说明 ↓](#zh-100)

First public release of TacitMemory, a local-first personal memory system for AI coding clients over MCP.

### Added
- **Structured Markdown memory**: plain-text Git repository under `~/.tacit/memory` with persona, workstreams, topic pages, and monthly activity logs.
- **Cross-client MCP service**: single local HTTP server supporting multiple AI coding clients concurrently, with one-command binding presets and generated skills.
- **Hybrid retrieval and consolidation**: local hybrid search combining full-text, vector, and rerank scoring, plus LLM-assisted judgment and consolidation workflows.
- **Web UI**: built-in management console with dashboard, recall trace inspection, memory browser, prompt editor, and settings.
- **Backup and multi-machine sync**: automated local backups, optional WebDAV remote backups, and Git-based multi-machine memory synchronization.
- **Prebuilt binaries**: self-contained releases for Windows (`win-x64`), macOS (`osx-arm64`), and Linux (`linux-x64`) with SHA-256 checksums and build provenance attestations.

---

<a id="zh-100"></a>
<details>
<summary><strong>中文说明（点击展开）</strong></summary>

TacitMemory 首个正式公开版本，面向 AI 编码客户端的本地优先、白盒个人记忆系统。

### 新增
- **结构化 Markdown 记忆**：基于 `~/.tacit/memory` 纯文本 Git 仓库，分层维护画像、主线、细节页与按月活动记录。
- **跨客户端 MCP 服务**：单个本地常驻 HTTP 服务支持多客户端并发读写，内置主流客户端一键绑定与 Skill 生成。
- **混合检索与整理**：结合全文、向量与重排的本地混合检索，配合辅助模型判断与定期整理流程。
- **Web 管理界面**：内置仪表盘、检索追踪、记忆浏览、提示词编辑与可视化配置页。
- **备份与多机同步**：支持本地自动备份、WebDAV 远端备份以及基于 Git 的多机记忆同步。
- **三平台预编译包**：提供 Windows（`win-x64`）、macOS（`osx-arm64`）与 Linux（`linux-x64`）自包含发行包，附带 SHA-256 校验与构建来源证明。

</details>
