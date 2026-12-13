# Changelog

All user-visible changes are recorded here starting from `1.0.0`. When a `v*` tag is pushed, the release workflow extracts the matching version section as the GitHub Release notes.

Format: each release has a `## <version> - <date>` heading (without the `v` prefix), with English above and Chinese below. Upcoming changes live under `## Unreleased`.

## Unreleased

### Breaking Changes & Removals
- **Evergreen 3-key Page format**: Narrowed `pages/<slug>.md` frontmatter to `title` (required single-line), `summary` (required single-line), and `updated` (`YYYY-MM-DD`), with a non-empty body enforced by `tacit check`. Removed `type`, `tags`, `verified`, `supersedes`, `deprecated`, and special `## Sources` handling; obsolete pages are edited in place or deleted (history stays in Git and `raw/`).
- **Native file editing for Pages**: Removed `tacit page new`, `update`, `corroborate`, `supersede`, `history`, `get`, their HTTP endpoints, `Gatekeeper`, and `PageEdit`. Agents edit `pages/<slug>.md` directly and validate with `tacit check`; the file watcher reindexes, embeds, commits, and pushes automatically. Removed model gating (`RequireModels`) from workstream writes (`POST /api/workstreams`, `PUT /api/workstreams/{name}`).
- **Independent Pages & Raw search pipelines**: Removed mixed-pool `tacit search` and `POST /api/search`; added symmetric `tacit page search <query> [--limit N] [--json]` (`POST /api/pages/search`) and `tacit raw search <query> [filters] [--fast] [--limit N] [--json]` (`POST /api/raw/search`) with dedicated DTOs. Removed `tag`/`type`/`deprecated` filtering from `tacit page list` and `GET /api/pages` (now supports `--limit` / `?limit=` sorted by `updated` desc with line counts and summaries).
- **Pluginized transcript capture (`clients[].capture`)**: Removed built-in C# client transcript parsers (`claude`, `omp`, `antigravity`) and retired `clients[].format` in `config.yaml` (now rejected on load). Replaced them with Capture Plugin Protocol v1 (`clients[].capture` command array, optional `sessionsDir`, single invocation per client, host-enforced validation and redaction, per-client atomic fault isolation) and shipped zero-dependency Python 3 reference plugins under `plugins/capture/` (`claude.py`, `omp.py`, `antigravity.py`) with fixture tests and [`docs/capture-plugins.md`](docs/capture-plugins.md). Moved local watermarks from `state/transcripts.json` to an isolated SQLite database `state/capture.db` (untouched by `tacit reindex`).

### Retrieval, Raw Maintenance & Guardrails
- **Raw index `v2-4`, 3-way chunking & upgraded `raw search` / `list` / `show`**: Bumped `SearchIndex` schema to `v2-4` with an 8-column `raw_sessions` metadata table, synchronous Raw index refresh on mutations, and 3-way transcript chunking (folded `[N tools]` in `chunks.text`, pure dialogue in `chunks.embed`, bounded deduplicated tool summaries in `chunks_fts`, zero pure-tool chunks). Upgraded `tacit raw search` with SQL pre-filtering (`--machine`, `--client`, `--cwd`, `--since`, `--until`), zero-model `--fast` FTS5 search with SQL window grouping, local-date Decision headers with temporal-preference instructions, and compact ~320-char `Match:` cards. Upgraded `tacit raw list` (`--cwd`, `--since`, compact local timestamps) and `tacit raw show` (clean Markdown dialogue rendering, folded consecutive tools with `--tools` expansion, `--to`, `--tail`, and header metadata).
- **Raw maintenance commands**: Enhanced `tacit raw scan` with `--client`, `--rescan` (re-parses source sessions in place without deleting old archives), and per-client error reporting (`clients[].error`, CLI exit code 1 on any failure). Added machine-scoped `tacit raw clear [<id>] [--client <name>] --yes` (`POST /api/raw/clear`) with safe Git deletion commits and cursor retention on single-session clears.
- **Contextual Pages search & compact cards**: Bumped `SearchIndex` schema to `v2-3` (rebuilds automatically on startup), indexing `title` + `summary` as contextual prefixes for both FTS5 and embeddings and recording 1-based original file line ranges (`pages/<slug>.md#L<from>-<to>`). Pages search uses a pure 16-page candidate pool (no `[[slug]]` graph expansion), keeps matches with `P >= 0.01` up to `--limit` (default `topK = 5`), appends an adaptive truncation notice when more matches exist, and renders compact cards with a ~240-character single-line `Match:` window and valid relative `Links:`.
- **`ws show` referenced pages**: `tacit ws show <name>` and `GET /api/workstreams/{name}` now scan `[[slug]]` links outside code blocks and append a read-only `--- Referenced pages ---` summary list (`referencedPages` in JSON).
- **Stronger `tacit check` & Web alignment**: `tacit check` now validates the 3-key Page schema, non-empty bodies, `[[slug]]` dead links in both `pages/` and `workstreams/`, and high-confidence secrets across `persona.md`, `workstreams/`, and `pages/`. Updated managed blocks, `tacit guide`, benchmark corpus, and Web UI (`Pages` view & `Pages`/`Raw` search switcher).

---

### 破坏性变更与移除
- **常青三键 Page 格式**：`pages/<slug>.md` 页头收敛为 `title`（必填单行）、`summary`（必填单行）与 `updated`（`YYYY-MM-DD`），`tacit check` 校验正文非空；移除 `type`、`tags`、`verified`、`supersedes`、`deprecated` 与 `## Sources` 特殊解析，过时页面直接就地修改或删除文件（历史留存于 Git 与 `raw/`）。
- **Pages 回归原生文件编辑**：移除 `tacit page new` / `update` / `corroborate` / `supersede` / `history` / `get`、对应 HTTP 端点、写入查重守门员（`Gatekeeper`）与 `PageEdit`；Agent 直接增删改 `pages/<slug>.md` 并运行 `tacit check`，后台文件监听自动刷新索引、补向量、提交并推送；同时解除主线写入（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）的辅助模型门控。
- **独立 Pages / Raw 检索双管道**：移除混池 `tacit search` 与 `POST /api/search`，新增对称入口 `tacit page search <query> [--limit N] [--json]`（`POST /api/pages/search`）与 `tacit raw search <query> [filters] [--fast] [--limit N] [--json]`（`POST /api/raw/search`）及独立 DTO；`tacit page list` 与 `GET /api/pages` 移除 `tag` / `type` / `deprecated` 过滤，改按 `updated` 降序输出相对路径、更新日期、行数、标题与摘要并支持 `--limit` / `?limit=`。
- **原始对话全员插件化采集（`clients[].capture`）**：移除核心内置 C# 解析器（`claude`、`omp`、`antigravity`）与 `config.yaml` 中已退役的 `clients[].format`（加载时拒绝报错）；改为 Capture Plugin Protocol v1（`clients[].capture` 命令参数数组、`sessionsDir` 可选、每端单次调用、宿主强制校验与脱敏、单端原子容错），随仓库在 `plugins/capture/` 提供零依赖 Python 3 参考插件（`claude.py`、`omp.py`、`antigravity.py`）、夹具测试与 [`docs/capture-plugins.md`](docs/capture-plugins.md)。本机采集水位线从 `state/transcripts.json` 迁至独立 SQLite `state/capture.db`（`tacit reindex` 绝不触碰）。

### 检索、Raw 维护与护栏
- **Raw 索引 `v2-4`、切块三路分离与 `raw search` / `list` / `show` 升级**：`SearchIndex` 升级至 `v2-4`，新增 8 列 `raw_sessions` 元数据表与改写后同步刷新不变量，切块实现三路分离（`chunks.text` 折 `[N tools]`、`chunks.embed` 纯对话、`chunks_fts` 轻附 ≤250 字去重工具线索，杜绝纯工具块）。`tacit raw search` 新增 SQL 前置过滤（`--machine`、`--client`、`--cwd`、`--since`、`--until`）、跳过模型门控的 `--fast` 纯 FTS5 快搜（SQL 窗口按会话分组）、带本地日期与时序偏好指令的裁判精排及约 320 字 `Match:` 精简卡片；`tacit raw list` 新增 `--cwd` / `--since` 与紧凑本地时间输出；`tacit raw show` 升级为干净 Markdown 对话渲染、默认折叠连续工具（`--tools` 展开）并支持 `--to` / `--tail`。
- **Raw 维护操作补齐**：`tacit raw scan` 增强 `--client`、`--rescan`（原位重解析不删老档）与按端错误明细（`clients[].error`，有错退码 `1`）；新增严格限定本机的 `tacit raw clear [<id>] [--client <name>] --yes`（`POST /api/raw/clear`），安全提交 Git 删除变更并在单删时保留 `cursor` 防复活。
- **Pages 上下文检索与精简卡片**：`SearchIndex` 升级至 `v2-3`（启动自动重建），FTS5 与向量编码均拼接 `title` + `summary` 上下文前缀，切块精确记录 1-based 原文件行号 `pages/<slug>.md#L<from>-<to>`；纯 Pages 16 篇候选池（不做 `[[slug]]` 图扩池）经决策模型精排，保留 `P >= 0.01` 的相关页并按 `--limit`（默认 `topK = 5`）输出精简卡片（约 240 字单行 `Match:` 窗口与去重有效的 `Links:`），发生截断时附带总数提示。
- **`ws show` 附带引用页摘要**：`tacit ws show <name>` 与 `GET /api/workstreams/{name}` 自动扫描正文代码块之外的 `[[slug]]`，末尾追加只读 `--- Referenced pages ---` 摘要列表（JSON 附 `referencedPages`）。
- **`tacit check` 护栏增强与 Web 对齐**：`tacit check` 新增三键 Page 校验、空正文报错、`pages/` 与 `workstreams/` 双目录 `[[slug]]` 死链检测，以及覆盖 `persona.md`、`workstreams/`、`pages/` 的高置信度秘钥检测；同步更新托管区块、`tacit guide`、基准语料与 Web 界面（Pages 列表/详情与 Pages/Raw 检索切换）。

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
- **Upgrading from v1**: v2 introduces breaking changes to repository layout, `config.yaml`, and client integration; follow [`docs/migration-v2.md`](docs/migration-v2.md) for the one-time migration and `tacit check` verification.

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
- **从 v1 升级**：v2 对记忆仓库结构、`config.yaml` 与客户端接入方式有破坏性改动，请按 [`docs/migration-v2.md`](docs/migration-v2.md) 完成一次性迁移与 `tacit check` 验收。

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
