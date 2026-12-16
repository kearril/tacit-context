# Changelog

All user-visible changes are recorded here starting from `1.0.0`. When a `v*` tag is pushed, the release workflow extracts the matching version section as the GitHub Release notes.

Format: each release has a `## <version> - <date>` heading (without the `v` prefix), with English above and Chinese below. Upcoming changes live under `## Unreleased`.

## Unreleased

### Breaking Changes
- **Removed `clients[].sessionsDir` and upgraded Capture Plugin Protocol to v1.1**: Removed `sessionsDir` from `config.yaml`, client presets, Settings HTTP API / OpenAPI contract, Web UI client form, and capture plugin `stdin` payloads, leaving source discovery entirely to each plugin. Upgraded the `version` field in `stdin` JSON to string `"1.1"`. Reference plugins under `plugins/capture/` (`claude.py`, `omp.py`, `antigravity.py`) now default to each client's standard sessions folder and accept an optional `--sessions-dir <path>` override. When upgrading, remove `sessionsDir` entries from `config.yaml` and refresh any locally copied reference plugins.

### CLI
- **Added `tacit page show <slug>`**: prints a page's Markdown body without frontmatter and accepts `slug`, `slug.md` or `pages/slug.md`; `--json` returns the original page document. `tacit page list` now prints compact `path  date  title` rows by default and accepts `--verbose` for line counts and summaries.
- **Leaner `tacit ws show` output**: strips frontmatter and omits a `## References` section that only repeats wikilinks, while keeping the resolved referenced-pages summary list.
- **Aligned agent prompts and help**: the client managed block now names `tacit page show <slug>` and `tacit raw show <id>[#Lfrom-to]`, and `tacit guide` / `tacit help` cover the new and updated commands.

### Fixes
- **Settings asks before in-app navigation drops unsaved edits**: Leaving the Settings page through the top navigation with unsaved changes now opens a confirmation dialog instead of discarding them silently.
- **Unknown workstream status is shown**: A workstream whose front matter `status` is not `active`, `paused` or `done` now shows an "unknown status" badge in the Web UI; picking a status fixes the file.

---

### 破坏性变更
- **移除 `clients[].sessionsDir` 并将采集插件协议升级至 v1.1**：从 `config.yaml`、内置客户端预设、设置 HTTP 接口 / OpenAPI 契约、Web 客户端表单及插件 `stdin` 请求体中彻底移除 `sessionsDir`，将数据源发现与路径管理完全交由插件自行决定；`stdin` 中的 `version` 字段升级为字符串 `"1.1"`。仓库 `plugins/capture/` 下的三份参考插件（`claude.py`、`omp.py`、`antigravity.py`）改为内置各自标准默认目录并提供可选 `--sessions-dir <路径>` 覆盖参数。升级现有环境时请删除 `config.yaml` 中的 `sessionsDir` 键并同步更新本地复制的参考插件。

### 命令行
- **新增 `tacit page show <slug>`**：打印页面 Markdown 正文（不含 frontmatter），接受 `slug`、`slug.md` 或 `pages/slug.md`，`--json` 返回原始页面文档；`tacit page list` 默认改为紧凑的 `路径  日期  标题` 输出，新增 `--verbose` 恢复行数与摘要。
- **精简 `tacit ws show` 输出**：去掉 frontmatter，并省略只重复 wikilink 的 `## References` 小节，同时保留末尾展开的引用页摘要列表。
- **同步 Agent 提示与帮助**：客户端托管区块补上 `tacit page show <slug>` 与 `tacit raw show <id>[#Lfrom-to]`，`tacit guide` 与 `tacit help` 同步新命令与选项。

### 修复
- **设置页站内跳转前提示未保存更改**：设置页存在未保存更改时，通过顶部导航离开会弹出确认框，不再静默丢弃修改。
- **显示未知的 Workstream 状态**：frontmatter 中 `status` 不是 `active`、`paused`、`done` 的主线，在 Web 界面显示“未知状态”徽标，选择任一状态即可修正文件。

## 2.1.1 - 2026-12-14

### Performance
- **Faster CLI cold start**: Release binaries now ship ReadyToRun-precompiled without single-file decompression overhead, cutting typical CLI invocation latency by ~5x on macOS (e.g. `tacit status` and `tacit ws list` drop from ~180–190 ms to ~35–37 ms) with similar reductions on Windows and Linux.
- **Skip proxy lookup on loopback CLI requests**: `tacit` CLI calls to `127.0.0.1` now bypass system proxy detection, eliminating unnecessary Windows registry/WinINet startup latency when a system proxy is configured.

---

### 性能
- **大幅缩短 CLI 冷启动耗时**：发行版二进制默认启用 ReadyToRun 预编译并关闭单文件启动期解压，CLI 单次调用延迟显著下降（macOS 实测 `tacit status`、`tacit ws list` 由 ~180–190 ms 降至 ~35–37 ms，Windows 与 Linux 同步受益）。
- **本地回环请求跳过系统代理探测**：`tacit` 调用 `127.0.0.1` 本地服务时不再触发系统代理查询，消除 Windows 启用系统代理时的额外启动延迟。

## 2.1.0 - 2026-12-14

### Breaking Changes & Removals
- **Renamed to TacitContext & `context/` repository**: Renamed the project to **TacitContext** (CLI binary remains `tacit`). Renamed the curated context repository from `memory/` to `context/` and the config key from `memory.path` to `context.path` (rename `~/.tacit/memory` to `~/.tacit/context` and update `config.yaml` when upgrading an existing home).
- **Evergreen 3-key Pages & native file editing**: Narrowed `pages/<slug>.md` frontmatter to `title` (required single-line), `summary` (required single-line), and `updated` (`YYYY-MM-DD`), with a non-empty body enforced by `tacit check`. Removed `tacit page new`, `update`, `corroborate`, `supersede`, `history`, `get`, their HTTP endpoints, and write-time duplicate gating; agents edit `pages/<slug>.md` directly and validate with `tacit check` while the file watcher reindexes, embeds, commits, and pushes automatically. Removed auxiliary model gating from workstream writes (`POST /api/workstreams`, `PUT /api/workstreams/{name}`).
- **Independent Pages & Raw search pipelines**: Removed mixed-pool `tacit search` and `POST /api/search`; added symmetric `tacit page search <query> [--limit N] [--json]` (`POST /api/pages/search`) and `tacit raw search <query> [filters] [--fast] [--limit N] [--json]` (`POST /api/raw/search`). `tacit page list` and `GET /api/pages` now sort by `updated` desc with line counts, summaries, and `--limit` / `?limit=`.
- **Pluginized transcript capture (`clients[].capture`)**: Removed built-in client transcript parsers and retired `clients[].format` in `config.yaml`. Replaced them with Capture Plugin Protocol v1 (`clients[].capture` command array and optional `sessionsDir`), shipping zero-dependency Python 3 reference plugins under `plugins/capture/` (`claude.py`, `omp.py`, `antigravity.py`) and [`docs/capture-plugins.md`](docs/capture-plugins.md). Moved local capture watermarks to an isolated `state/capture.db` untouched by `tacit reindex`.
- **Removed v1 legacy compatibility**: Dropped retired v1 write-journal replay branches, legacy commit history parsing, and v1 directory layout checks.

### Retrieval, Raw Maintenance & CLI
- **Upgraded `raw search`, `list` & `show`**: Added metadata pre-filtering (`--machine`, `--client`, `--cwd`, `--since`, `--until`), zero-model `--fast` full-text search, and local-date temporal-preference decision ranking to `tacit raw search`, with 3-way transcript chunking (pure dialogue embeddings, bounded deduplicated tool clues in FTS5, folded `[N tools]` excerpts). Added `--cwd` and `--since` to `tacit raw list`; upgraded `tacit raw show` to render clean Markdown dialogue with folded consecutive tools (`--tools` expands), `--to`, and `--tail`.
- **Raw maintenance commands**: Added `--client`, `--rescan` (re-parses source sessions in place without deleting older archives), and per-client error reporting to `tacit raw scan`; added machine-scoped `tacit raw clear [<id>] [--client <name>] --yes` (`POST /api/raw/clear`) with safe Git deletion commits and cursor retention on single-session clears.
- **Contextual Pages search & `ws show` referenced pages**: Pages search indexes `title` + `summary` context prefixes and returns compact cards with 1-based line ranges (`pages/<slug>.md#L<from>-<to>`) and valid `Links:`. `tacit ws show <name>` and `GET /api/workstreams/{name}` append summaries of all `[[slug]]` pages referenced in the body.
- **Unified CLI ergonomics, `tacit restart` & stronger `tacit check`**: Added `tacit restart` to reload `config.yaml` in place and wait for apply or rollback; standardized `--json` support across all commands except `init`, `serve`, `guide`, and `help`; expanded `tacit status` and tightened root help and managed-block/guide search instructions. `tacit check` now validates 3-key Page headers, non-empty bodies, `[[slug]]` dead links across `pages/` and `workstreams/`, and high-confidence secrets.

### Clean-Slate Web Console
- **Rebuilt light/dark desktop Web UI**: Replaced the legacy WebGL2 paper interface, bundled font packages, and dedicated Web search page with a lightweight desktop-first console built on `shadcn/ui` (Base UI) and Tailwind CSS v4 with Light / Dark / System themes.
- **Flat 7-view navigation & local filtering**: Fixed sidebar covering `Overview`, `Persona`, `Workstreams`, `Pages`, `Raw`, `Settings` (`Config` & `Logs`), and `About`, with instant local list filtering, workstream status switching, live model probing, configuration editing, log viewing, and sync/reindex/capture/clear/restart actions.

---

### 破坏性变更与移除
- **项目更名为 TacitContext 与 `context/` 仓库**：项目更名为 **TacitContext**（命令行名仍为 `tacit`），主提炼仓目录由 `memory/` 更名为 `context/`，配置键由 `memory.path` 改为 `context.path`（老环境升级时将 `~/.tacit/memory` 重命名为 `~/.tacit/context` 并同步更新 `config.yaml`）。
- **常青三键 Pages 与原生文件编辑**：`pages/<slug>.md` 页头收敛为 `title`（必填单行）、`summary`（必填单行）与 `updated`（`YYYY-MM-DD`），`tacit check` 强制正文非空；移除 `tacit page new` / `update` / `corroborate` / `supersede` / `history` / `get`、对应 HTTP 端点与写前查重守门员，Agent 直接编辑文件并跑 `tacit check`，后台文件监听自动刷新索引、补向量、提交并推送；同时解除主线写入（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）的辅助模型门控。
- **独立 Pages / Raw 检索双管道**：移除混池 `tacit search` 与 `POST /api/search`，新增对称入口 `tacit page search <query> [--limit N] [--json]`（`POST /api/pages/search`）与 `tacit raw search <query> [filters] [--fast] [--limit N] [--json]`（`POST /api/raw/search`）；`tacit page list` 与 `GET /api/pages` 改为按 `updated` 降序输出行数与摘要，并支持 `--limit` / `?limit=`。
- **原始对话全员插件化采集（`clients[].capture`）**：移除核心内置客户端解析器与已退役的 `clients[].format` 配置键，改为 Capture Plugin Protocol v1（`clients[].capture` 命令数组与可选 `sessionsDir`），仓库 `plugins/capture/` 附带零依赖 Python 3 参考插件（`claude.py`、`omp.py`、`antigravity.py`）与 [`docs/capture-plugins.md`](docs/capture-plugins.md)；本机采集水位线迁至独立 `state/capture.db`（`tacit reindex` 不触碰）。
- **清零 v1 历史兼容**：移除已退役的 v1 写入回放分支、历史提交兼容解析与旧目录结构检查。

### 检索、Raw 维护与 CLI
- **`raw search` / `list` / `show` 升级**：`tacit raw search` 新增元数据前置过滤（`--machine`、`--client`、`--cwd`、`--since`、`--until`）、零模型 `--fast` 纯词法快搜与本地日期时序偏好精排，底层采用切块三路分离（向量仅编码纯对话、FTS5 轻附去重工具线索、展示折叠连续 `[N tools]`）；`tacit raw list` 支持 `--cwd` / `--since`；`tacit raw show` 渲染干净 Markdown 对话、默认折叠连续工具（`--tools` 展开）并支持 `--to` / `--tail`。
- **Raw 维护命令补齐**：`tacit raw scan` 新增 `--client`、`--rescan`（原位重解析源会话不删老档）与按端错误明细；新增限定本机的 `tacit raw clear [<id>] [--client <name>] --yes`（`POST /api/raw/clear`），安全提交 Git 删除变更并在单删时保留 `cursor` 防复活。
- **Pages 上下文检索与 `ws show` 引用页联动**：Pages 检索自动拼接 `title` + `summary` 上下文前缀，命中卡片附原文件行号（`pages/<slug>.md#L<from>-<to>`）与有效 `Links:`；`tacit ws show <name>` 与 `GET /api/workstreams/{name}` 自动展开正文引用的 `[[slug]]` 页面摘要。
- **统一 CLI 体验、`tacit restart` 与更强的 `tacit check`**：新增 `tacit restart` 原地重载 `config.yaml` 并等待生效或回滚；除 `init`、`serve`、`guide`、`help` 外全部命令统一支持 `--json`；精简根帮助、丰富 `tacit status` 诊断输出并精修托管区块与 `tacit guide` 检索/写入引导；`tacit check` 增强三键页头、空正文、双目录 `[[slug]]` 死链与高置信度秘钥校验。

### 全新双主题 Web 控制台
- **轻量化双主题桌面界面重建**：移除旧版 WebGL2 纸面渲染、本地字体包与独立 Web 搜索页，基于 `shadcn/ui`（Base UI）与 Tailwind CSS v4 重建支持浅色 / 深色 / 跟随系统的桌面优先控制台。
- **7 页扁平导航与本地过滤**：左侧固定导航平铺 `Overview`、`Persona`、`Workstreams`、`Pages`、`Raw`、`Settings`（配置与日志）与 `About`，支持四层列表本地即时过滤、主线状态切换、配置编辑与模型直测、日志查看及同步、重建索引、采集、清理与重启操作。

## 2.0.1 - 2026-12-12

### Breaking Changes & Removals
- **Single-command read-only Persona CLI**: Replaced `tacit rules` (`list`, `show`, `add`, `--all`) and `tacit review` (`list`, `approve`, `reject`) with `tacit persona <domain> [--client <name>]`.
- **Retired `candidates.md` approval flow & Persona duplicate gate**: Removed `candidates.md` staging/review, Persona rule duplicate checking (keeping the 1-step duplicate gate for `page new`), the `/api/rules*` and `/api/candidates*` HTTP endpoints, candidate counts in `GET /api/status` and `GET /api/activity/{date}`, and the Today page's sticky-note review board. Domain filtering moved to `GET /api/persona/{domain}` (keeping `GET /api/persona` for the raw file).
- **Simplified Workstream CLI & HTTP write API**: Replaced `tacit ws set`, `tacit ws log`, and `tacit ws status` with `tacit ws new <name> --summary ...` and `tacit ws update <name> [--status ...] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log ...]` (single atomic commit, refusing overwrites and missing targets). Removed `--status` filtering from `tacit ws list` and `GET /api/workstreams` (now grouped by `active` → `paused` → `done`), and collapsed `/section`, `/log`, `/status` into `POST /api/workstreams` and `PUT /api/workstreams/{name}`.

### Workflow & Compatibility
- **Direct file editing for `persona.md` and custom workstream sections**: Agents edit `persona.md` directly after user confirmation (and may edit `workstreams/<name>.md` directly for custom sections), validate with `tacit check`, and rely on the file watcher to refresh managed blocks, commit, and push automatically. Offline `tacit guide` now prints the machine's resolved `memory/` root directory with relative layer paths.
- **Workstream `## Log` cap reduced to 4**: Rolling `## Log` retention decreased from `10` to `4` entries (older entries stay in Git history).
- **Upgrade compatibility**: `tacit init` no longer creates `candidates.md` or writes `/candidates.md merge=union` to `memory/.gitattributes`. `tacit check` ignores leftover `candidates.md`; conflict replay skips retired `rule-add`/`review-*` entries and still replays legacy `ws-set`/`ws-log`/`ws-status` entries; Today activity renders historical `persona: add rule` and `ws: set/log/status` commits.

---

### 破坏性变更与移除
- **收敛为单层只读 Persona CLI**：以 `tacit persona <domain> [--client <name>]` 替代 `tacit rules`（`list` / `show` / `add`、`--all`）与 `tacit review`（`list` / `approve` / `reject`）。
- **退役 `candidates.md` 候选审批流与 Persona 规则查重**：移除 `candidates.md` 暂存与审批流程、Persona 规则查重守门员（`page new` 1 步查重保持不变）、全部 `/api/rules*` 与 `/api/candidates*` HTTP 端点、`GET /api/status` 与 `GET /api/activity/{date}` 中的候选字段，以及 Web 今日页待审便利贴板；领域过滤查询迁至 `GET /api/persona/{domain}`（保留 `GET /api/persona` 读取原文）。
- **主线 CLI 与写入 API 极简化**：以 `tacit ws new <name> --summary ...` 与 `tacit ws update <name> [--status ...] [--summary ...] [--background ...] [--conventions ...] [--state ...] [--log ...]` 替代 `tacit ws set`、`tacit ws log` 与 `tacit ws status`（多字段单次原子提交，拒绝覆盖已有主线或向不存在主线误建）；移除 `tacit ws list` 与 `GET /api/workstreams` 的 `status` 过滤（按 `active` → `paused` → `done` 分组返回全部主线）；后端 `/section`、`/log`、`/status` 收拢为 `POST /api/workstreams` 与 `PUT /api/workstreams/{name}`。

### 工作流与升级兼容
- **`persona.md` 与主线自定义节直接编辑**：Agent 经用户确认后直接编辑 `persona.md`（低频精修主线或维护自定义小节可直接编辑 `workstreams/<name>.md`），配合 `tacit check` 校验与文件监听自动刷新托管区块、提交与推送；离线 `tacit guide` 改为输出本机 `memory/` 根目录绝对路径。
- **主线 `## Log` 上限收紧至 4 条**：`## Log` 滚动保留条数由 `10` 条降为 `4` 条，更早记录留存于 Git 历史。
- **旧仓库平滑兼容**：`tacit init` 不再创建 `candidates.md` 或写入 `/candidates.md merge=union`；`tacit check` 忽略旧仓库残留的 `candidates.md`；冲突重放自动跳过已退役的 `rule-add` / `review-*` 并继续重放旧 `ws-set` / `ws-log` / `ws-status` 记录；今日页活动流继续渲染历史 `persona: add rule` 与 `ws: set/log/status` 提交。

## 2.0.0 - 2026-12-10

Major v2 release built around a person-centered, dual-repo white-box memory architecture, a pure CLI workflow, single-shot decision-gated retrieval, automatic transcript capture, and a rebuilt paper-desk Web UI.

### Core Architecture
- **Pure CLI + managed context blocks**: Replaced the local HTTP MCP server and client Skill symlinks with a noun-verb `tacit` CLI (`search`, `page`, `ws`, `rules`, `review`, `raw`, `guide`) and filtered `<!-- tacit:begin ... -->` context blocks supporting `{machine,client|client}` scoping.
- **Dual-repo four-layer memory**: Split storage into curated Markdown (`memory/`: Persona, Workstreams, flat Pages) and redacted primary session transcripts (`raw/`) across two independent private Git repositories, organizing memory around the user and ongoing efforts across general and developer agents.

### Retrieval, Gatekeeper & Capture
- **Two-layer hybrid retrieval without a reranker**: Removed `models.reranker`; searches fuse Pages (with `supersedes` and `[[slug]]` graph expansion) and Transcripts into up to 16 full chunks scored alongside `none` in one decision-model call (default `abstainThreshold = 0.85`).
- **1-step write gatekeeper & secret blocking**: New pages and rules run a single duplicate check before writing while blocking suspected secrets; active sessions retain full control over updating, corroborating, or superseding existing entries.
- **Automatic multi-client transcript capture**: Added background capture for Claude Code, Oh My Pi (`omp`), and Antigravity (`agy`), extracting native session titles and single-line tool intents while filtering subagent logs, noise, and redacting credentials.

### Web UI & Experience
- **Rebuilt paper-desk Web UI**: Redesigned into Today (18-week heatmap, daylight activity ruler, one-click candidate approval), Memory (Persona, Workstreams, Pages, Transcript Reader, Dual-Layer Search), and Settings, with a new folded-paper app icon, self-hosted fonts, and a configurable WebGL2 tactile paper engine (`/ui/settings/appearance`).
- **Out-of-the-box private-network setup**: Removed login passwords, built-in zip/WebDAV backups, and external prompt overrides. The service listens on all interfaces for loopback and private-network peers only (LAN / Tailscale), starts cleanly before models are configured, and supports inline model probing and in-process restart from Web Settings.
- **Rate-limit-free update checks**: Resolved the latest release on the server via GitHub's `releases/latest` redirect with a 5-hour cache instead of unauthenticated per-browser GitHub API requests.

### Packaging & Migration
- **Four-target prebuilt packages**: Added native `linux-arm64` releases alongside `osx-arm64`, `win-x64`, and `linux-x64`, with automated Homebrew and Scoop updates.
- **Upgrading from v1**: v2 introduces breaking changes to repository layout, `config.yaml`, and client integration; migrate existing data to the v2 layout and verify with `tacit check`.

---

v2 架构级大版本发布：围绕人本身重构为双 Git 仓白盒记忆、纯 CLI 与托管区块、单次决策门控的双层检索、多端原始对话自动采集，以及全新纸面书桌 Web 界面。

### 核心架构
- **纯 CLI + 上下文托管区块**：移除本地 HTTP MCP 服务端与客户端 Skill 链接，改为直觉化的 `tacit` CLI（`search`、`page`、`ws`、`rules`、`review`、`raw`、`guide`）与支持 `{machine,client|client}` 过滤的 `<!-- tacit:begin ... -->` 托管区块。
- **双仓四层记忆**：将长期提炼记忆（`memory/`：画像、主线、扁平细节页）与脱敏原始对话（`raw/`）拆分为两个独立私有 Git 仓库，围绕人本身及各类持续事务组织记忆，兼容通用个人 Agent 与开发类客户端。

### 检索、守门与会话采集
- **移除 Reranker，改用双层混合检索与单次决策门控**：细节页（含 `supersedes` 与 `[[slug]]` 演进图扩展）与原始对话双层融合后，取至多 16 条完整切块一次性交给决策模型排序与弃答（默认 `abstainThreshold = 0.85`）。
- **1 步写前查重与凭据硬拦截**：新建细节页与规则在落盘前执行 1 次查重拦截与凭据硬检测，合并、印证或替代的决定权交还当前会话。
- **多端原始对话自动采集**：内置支持 Claude Code、Oh My Pi（`omp`）与 Antigravity（`agy`）后台自动采集，提取原生会话标题与单行工具意图摘要、过滤子代理与噪音并自动脱敏。

### Web 界面与开箱体验
- **全新纸面书桌 Web 界面**：重构为「今天（18 周热力图、日光尺、待确认便利贴一键拍板）」「记忆（画像、主线、细节页、原始对话阅读器、双层检索）」「设置」三页，启用全新折角纸页产品图标、全站本地分片字体与可在外观页调节的原生 WebGL2 纸面质感引擎。
- **私网直连与网页可视化配置**：移除登录密码、内置 zip/WebDAV 备份与外部提示词目录；服务监听全地址并仅放行本机与私网来源（局域网 / Tailscale），支持模型留空启动以便在网页完成模型直测、客户端预设接入与进程内重启生效。
- **更新检查不再触发 GitHub API 限流**：改由服务端读取 GitHub `releases/latest` 跳转获取最新版本并在内存中缓存 5 小时，不再由各浏览器直连未鉴权 GitHub API。

### 发布与升级
- **四架构预编译发布**：新增原生 `linux-arm64` 发行包（覆盖 `osx-arm64`、`win-x64`、`linux-x64`、`linux-arm64`），正式发版自动更新 Homebrew tap 与 Scoop bucket。
- **从 v1 升级**：v2 对记忆仓库结构、`config.yaml` 与客户端接入方式有破坏性改动，升级时需迁移至 v2 目录布局并用 `tacit check` 完成验收。

## 1.1.0 - 2026-11-22

- **Explicit page evolution (`supersedes`) and 1-hop graph recall**: Detail pages now support an optional `supersedes` header field via `write_page` (`create` / `update_header`) with cycle checks and consolidation format validation. Superseded pages are automatically treated as overturned in retrieval and workstream briefs, and `recall` performs bounded 1-hop expansion along `supersedes` and `related` links while surfacing status headers (`overturned -> <replacement>`) and concise `Links:` hints.
- **Better ranking for current decisions and detail pages**: Active replacements rank ahead of overturned decisions (even on legacy-phrased queries) without hiding historical rationale when queried directly. General searches prioritize detail pages over older single-line activities with gentle recency decay on activities only; explicit `kind=activities` searches remain unaffected.
- **Two-layer adaptive gating**: Raised the default `retrieval.minRerankScore` floor from `0.001` to `0.20` and added adaptive `topK` truncation (relative-to-best score cutoff and activity slot caps in general searches) so focused queries return concise results and out-of-corpus queries abstain cleanly.
- **Transparent Recall Trace & page evolution UI**: Recall Trace now displays graph-expansion badges, overturned states, raw vs. adjusted final scores, and adaptive cutoff fates (`BelowRelativeFloor`, `BeyondActivityCap`); detail page views now show `Superseded by`, `Supersedes`, and `Related` links alongside an overturned badge.
- **Expanded 92-query benchmark suite**: Added `current-state`, `activity-vs-page`, and `graph-hop` stress queries and `supersedes` chains, raising 92-query `Qwen3-0.6B` reference results from 94.7% → 100.0% Recall@5, 0.885 → 0.967 MRR, and 0% → 52.9% negative abstention.

---

- **显式页面演进（`supersedes`）与 1-hop 图扩展检索**：细节页新增可选 `supersedes` 页头字段，`write_page`（`create` / `update_header`）支持写入并校验存在性与无环约束，整理报告自动检查失效或成环引用；被取代的页面在检索与主线简报中自动视为已推翻，`recall` 沿 `supersedes` 与 `related` 执行有界 1-hop 扩展，并在结果中标注状态（`overturned -> <替代页>`）与精简 `Links:` 提示。
- **现行决定与细节页优先排序**：活跃替代页在现状提问与旧术语查询中自动排在已推翻旧页之前，直接追问历史原因时旧页仍可完整召回；通用检索中细节页优先于单行活动，仅对活动施加温和时间衰减（细节页零衰减），显式 `kind=activities` 检索不受影响。
- **两层自适应门控**：`retrieval.minRerankScore` 默认值由 `0.001` 提高至 `0.20`，并引入相对最佳分截断与通用检索活动槽位上限，减少无关尾项与低分误召回。
- **透明检索追踪与演进浏览界面**：Web 检索追踪新增图扩展来源徽标、已推翻标注、原始重排分与最终分对照及新增截断去向；细节页新增「被以下页面取代」「取代的页面」链接分组与已推翻徽标。
- **92 条查询基准扩展与提升**：扩充现状、活动与页面竞争及跨页关联压力查询并在内置语料中接入 `supersedes` 链，本地 `Qwen3-0.6B` 组合实测 Recall@5 由 94.7% 升至 100.0%，MRR 由 0.885 升至 0.967，负例拒答率由 0% 升至 52.9%。

## 1.0.1 - 2026-11-22

- **Faster local vector search & indexing**: Streamed zero-copy vector scanning with SIMD cosine distance, bounded top-K selection, and batched full-index sync—cutting 10,000-unit vector search latency by ~4× (to ~7.7 ms P50) and per-query allocations from ~46 MB to ~33 KB.
- **Automated package manager releases**: Added release workflow automation to update Homebrew tap and Scoop bucket on stable tags.
- **Retrieval & performance benchmarks**: Added an in-repo benchmark harness (`recall` and `perf`) with a 38-page / 78-query built-in corpus and benchmark guide (`docs/benchmarks.md`).
- **Documentation**: Updated README and upgrade guides covering Homebrew/Scoop installation, auxiliary model setups, and benchmark reference numbers.

---

- **本地向量检索与索引同步提速**：改用零拷贝流式向量扫描、SIMD 余弦距离、有界 Top-K 选择与批量事务同步；在 10,000 单元规模下，向量检索 P50 耗时降低约 4 倍（至 ~7.7 ms），单次查询内存分配由 ~46 MB 降至 ~33 KB。
- **自动更新包管理器渠道**：正式版 tag 发布时自动更新 Homebrew tap 与 Scoop bucket。
- **检索与性能基准套件**：新增仓库内基准工具（`recall` 与 `perf`）、内置 38 页 / 78 查询脱敏语料与基准指南（`docs/benchmarks.md`）。
- **文档完善**：补充 Homebrew / Scoop 安装与升级说明、辅助模型推荐方案及性能基准参考数据。

## 1.0.0 - 2026-11-21

First public release of TacitMemory, a local-first personal memory system for AI coding clients over MCP.

- **Structured Markdown memory**: Plain-text Git repository under `~/.tacit/memory` with persona, workstreams, topic pages, and monthly activity logs.
- **Cross-client MCP service**: Single local HTTP server supporting multiple AI coding clients concurrently, with one-command binding presets and generated skills.
- **Hybrid retrieval and consolidation**: Local hybrid search combining full-text, vector, and rerank scoring, plus LLM-assisted judgment and consolidation workflows.
- **Web UI**: Built-in management console with dashboard, recall trace inspection, memory browser, prompt editor, and settings.
- **Backup and multi-machine sync**: Automated local backups, optional WebDAV remote backups, and Git-based multi-machine memory synchronization.
- **Prebuilt binaries**: Self-contained releases for Windows (`win-x64`), macOS (`osx-arm64`), and Linux (`linux-x64`) with SHA-256 checksums and build provenance attestations.

---

TacitMemory 首个正式公开版本，面向 AI 编码客户端的本地优先、白盒个人记忆系统。

- **结构化 Markdown 记忆**：基于 `~/.tacit/memory` 纯文本 Git 仓库，分层维护画像、主线、细节页与按月活动记录。
- **跨客户端 MCP 服务**：单个本地常驻 HTTP 服务支持多客户端并发读写，内置主流客户端一键绑定与 Skill 生成。
- **混合检索与整理**：结合全文、向量与重排的本地混合检索，配合辅助模型判断与定期整理流程。
- **Web 管理界面**：内置仪表盘、检索追踪、记忆浏览、提示词编辑与可视化配置页。
- **备份与多机同步**：支持本地自动备份、WebDAV 远端备份以及基于 Git 的多机记忆同步。
- **三平台预编译包**：提供 Windows（`win-x64`）、macOS（`osx-arm64`）与 Linux（`linux-x64`）自包含发行包，附带 SHA-256 校验与构建来源证明。
