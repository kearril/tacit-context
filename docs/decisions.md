# TacitContext 架构决策（ADR）

记录当前有效、具备架构权衡意义的设计决定。决定被推翻时就地改写，不保留取代链；具体机制见 [`design.md`](design.md)，实测数据见 [`benchmarks.md`](benchmarks.md)。

## 1. 纯 CLI + 上下文托管区块，移除 MCP 与内置 Skill
- **决定**：各 AI Agent 通过托管区块加载常驻规则与主线索引，按需调用 Noun-Verb `tacit` CLI 读写检索；移除本地 `/mcp` 与客户端 Skill 链接。
- **理由**：现代 AI Agent 均具备终端执行能力，纯 CLI 零协议适配、对任意客户端通用，并省去 MCP 工具 schema 在每轮占用的大量上下文。
- **弃选**：继续维护 MCP 服务端与双通道并存；单命令 `--op` 路由壳。

## 2. 双 Git 仓四层分层：`context/` 与 `raw/` 分离
- **决定**：长期提炼上下文（Persona / Workstreams / Pages）与自动采集脱敏的原始对话（Transcripts）分属两个独立私有 Git 仓库，取消按月流水 `recent/` 与定时整理报告。
- **理由**：分仓保持 `context/` 的白盒清爽与干净提交历史；有原始对话作为兜底检索层后，`recent/` 流水与整理报告只会制造同步噪音。
- **弃选**：单仓混存原始对话；保留 `recent/` 与后台定时整理流程。

## 3. 扁平 `pages/<slug>.md` 与三键常青手册模型
- **决定**：所有细节页平铺于 `context/pages/`，页头仅保留 `title`、`summary`、`updated` 三键（`title` 与 `summary` 为必填单行，`updated` 为 `YYYY-MM-DD`，正文须非空），移除 `type`、`tags`、`verified`、`supersedes`、`deprecated` 与 `## Sources`；过时页面直接就地修改或删除文件（历史留存在 Git 与 `raw/`）。
- **理由**：个人手册库规模下，多字段分类、标签与废弃状态机带来的维护摩擦远大于收益；简明 `summary` 既服务 `page list` / `ws show` 快速扫览，又直接作为检索上下文前缀提升召回质量。
- **弃选**：维护六键知识图谱与 `deprecated` / `supersedes` 软废弃链；按专题分目录存放或为 Page 加主线外键字段。

## 4. Persona 极简化：直接编辑 `persona.md` 与单层 `tacit persona <domain>`
- **决定**：取消条目短码与字数/条数硬限制，保留 `{machine,client|client}` 复合过滤；退役 `candidates.md` 两阶段审批流与 Persona 规则查重；CLI 仅保留按需过滤单个领域的只读命令 `tacit persona <domain> [--client <name>]`，`persona.md` 的增删改交由 Agent 在用户同意后使用原生文件工具直接编辑（由 `tacit guide` 离线输出本机 `context/` 根目录绝对路径与格式规范，配合 `tacit check` 校验与文件监听 5 秒静默自动热刷新托管区块与提交）。
- **理由**：全局四节常驻上下文、Domain 条目精简，服务端规则查重与异步候选队列弊大于利且显著增加 Agent 判断心智；单层只读命令避免暗示写入子命令，原生文件编辑叠加现有文件监听即可闭环。
- **弃选**：继续维护 `candidates.md` 审批流与 `tacit review`；为 Persona 设计结构化 CLI 增删改子命令；在托管区块内直接塞入本地文件路径。

## 5. 独立 Pages/Raw 双管道检索：三路切块、SQL 预过滤、`--fast` 快搜与日期裁判
- **决定**：Pages（`tacit page search`）与 Raw（`tacit raw search`）保持完全独立的检索管道：
  - Pages 拼接 `title` + `summary` 前缀，纯 16 篇候选池（不做 `[[slug]]` 自动扩池）经单次决策模型精排与弃答（`abstainThreshold = 0.85`、`P >= 0.01`），返回约 240 字单行 `Match:` 与有效 `Links:` 的精简卡片；
  - Raw 升级 `SearchIndex` 至 `v2-4` 新增 8 列 `raw_sessions` 表支持 SQL 前置过滤（`machine`/`client`/`cwd`/`since`/`until`）与 `raw list` 毫秒查询，并在切块层实现三路分离（`chunks.text` 折叠连续工具为 `[N tools]`、`chunks.embed` 仅含 `title (project)` + 纯对话、`chunks_fts` 轻附 ≤250 字去重工具线索，绝不产出纯工具块）；新增零模型调用的 `--fast` 纯词法快搜；完整模式不做数学时间衰减，而在送裁判的选项头附真实本地日期与时序偏好指令，由决策模型判定新旧演进，返回约 320 字 `Match:` 精简卡片；`raw show` 渲染还原真实换行的干净对话 Markdown 并默认折叠连续工具。
- **理由**：原始对话包含大量重复工具调用且具有强时间演进性；将工具从向量层剥离同时保留 FTS5 词法线索可显著提升语义纯度又不丢精确命令召回；由决策模型结合真实日期判断新旧结论避免硬性时间衰减误杀久远但仍有效的决策；`--fast` 让精确词法排查在无模型或离线环境下零延迟可用。
- **弃选**：继续维持 Pages + Raw 混池检索、1-hop 图扩池或 Raw 输出整块原始 JSONL；在 RRF 层做数学指数时间衰减；引入 Rust 引擎或将原生 SQLite 替换为 Turso（验证其 Tantivy FTS 仍处实验期且未进入 .NET 支持矩阵、向量索引仍在路线图且缺乏多线程与 VACUUM）。

## 6. 原始对话全员插件化采集与独立本机水位线库
- **决定**：彻底移除核心内置的 `claude` / `omp` / `antigravity` C# 解析器与 `clients[].format` 配置键，改为源级单次调用 `stdin`/`stdout` 的外部插件协议（`clients[].capture`），宿主仅负责安全校验、强制脱敏、归档路径、Git 提交与索引同步；随仓库在 `plugins/capture/` 分发三份零依赖纯标准库 Python 3 参考插件（默认粒度：`meta` + `user` + `assistant` + 仅行动类 `tool`，丢弃 `thinking`、工具输出与只读探测）；将本机采集水位线迁至独立 SQLite `state/capture.db`（4 列 `capture_marks`），与可删重建的 `cache/index.db` 彻底隔离，并补齐本机范围的 `raw scan --client/--rescan` 与 `raw clear`。
- **理由**：各 AI 客户端日志格式演化频繁且用户对采集粒度有个性化需求，硬编码在核心二进制中维护成本高；全员插件化让任意新客户端零改核心即可接入，同时由宿主统一守住脱敏与路径安全底线；独立 `capture.db` 防止 `tacit reindex` 清掉采集进度并支撑 `raw clear <id>` 精准防复活。
- **弃选**：继续在核心内维护多端格式解析器或内置主观内容门槛；将 `raw/` 真相源改存 SQLite（会破坏多机 Git 文本合并并膨胀二进制历史）；将参考脚本内嵌进单文件二进制或由包管理器覆写；采集 `thinking` 块与工具原始输出。

## 7. Pages 全面回归原生文件编辑，移除写前查重守门员
- **决定**：移除全部 Page 写入/历史 CLI 与 HTTP 端点（`page new/update/corroborate/supersede/history/get`）、`Gatekeeper` 与 `PageEdit`；Agent 直接通过原生文件工具增删改 `pages/<slug>.md`，改前自行用 `tacit page search/list` 避免重复，改后跑 `tacit check`（含格式、双目录死链与高置信度秘钥校验），后台文件监听自动刷新索引、补向量、提交与推送；`ContextWrites` 仅保留不依赖辅助模型的 Workstream 原子写入（解除 `ws` 写的模型门控）。
- **理由**：现代 AI Agent 的原生文件读写远比拼装复杂 CLI `--body`/`--file` 参数可靠且无转义损耗；移除服务端写前查重与多套 Page 写端点显著收窄代码面，与 `persona.md` 的编辑范式保持统一。
- **弃选**：继续维护服务端 `Gatekeeper` 与多子命令 Page 写入接口；为 Pages 保留极薄的 `page new` / `page delete` 包装命令。

## 8. 原生系统 `git` + `origin` 单一远端 + 服务写入重放
- **决定**：远端唯一来源为各仓原生 Git `origin`；外部调用 `git` CLI，拉取冲突时优先从 `WriteJournal` 在远端之上重放未推送的服务写入，手改冲突则暂停交回原生 `git`。
- **理由**：避免 `config.yaml` 与 `.git/config` 漂移，复用本机 SSH/HTTPS 凭据且保持二进制轻巧；服务写入重放可自动消化绝大多数并发追加冲突。
- **弃选**：在 `config.yaml` 冗余配置远端；引入 `LibGit2Sharp`；内置强制覆盖选边向导。

## 9. 个人私网开箱即用：去登录密码、去内置备份、进程内整体重启
- **决定**：监听 `0.0.0.0` 但按直连源 IP 仅服务回环与私网；移除登录密码、内置 zip/WebDAV 备份与热重载状态机；允许模型留空启动以便在网页配置并进程内整体重启生效（`config.yaml` 只落盘非默认差值）。
- **理由**：双私有 Git 仓与私网已覆盖容灾与隔离需求，删去冗余子系统大幅降低故障面；秒级整体重启比逐项热重载更简单可靠，模型可后填解决首次启动死锁。
- **弃选**：仅监听回环；保留 Cookie 登录、WebDAV 备份与配置原文编辑模板。

## 10. 全英文结构词与单一内置文案
- **决定**：Markdown 结构标题、页头键名、托管区块、CLI 帮助、决策指令与日志统一使用英文，移除 `language` 配置与外部 `prompts/` 目录；上下文正文由用户自由使用任意语言。
- **理由**：消除双语模板同步负担与自定义提示词破坏模型契约的风险，跨语言 Agent 读取更稳定。
- **弃选**：按配置动态切换双语结构词与外部提示词覆盖目录。
