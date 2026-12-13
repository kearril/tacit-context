# TacitMemory 架构决策（ADR）

记录当前有效、具备架构权衡意义的设计决定。决定被推翻时就地改写，不保留取代链；具体机制见 [`design.md`](design.md)，实测数据见 [`benchmarks.md`](benchmarks.md)。

## 1. 纯 CLI + 上下文托管区块，移除 MCP 与内置 Skill
- **决定**：各 AI Agent 通过托管区块加载常驻规则与主线索引，按需调用 Noun-Verb `tacit` CLI 读写检索；移除本地 `/mcp` 与客户端 Skill 链接。
- **理由**：现代 AI Agent 均具备终端执行能力，纯 CLI 零协议适配、对任意客户端通用，并省去 MCP 工具 schema 在每轮占用的大量上下文。
- **弃选**：继续维护 MCP 服务端与双通道并存；单命令 `--op` 路由壳。

## 2. 双 Git 仓四层分层：`memory/` 与 `raw/` 分离
- **决定**：长期提炼记忆（Persona / Workstreams / Pages）与自动采集脱敏的原始对话（Transcripts）分属两个独立私有 Git 仓库，取消按月流水 `recent/` 与定时整理报告。
- **理由**：分仓保持 `memory/` 的白盒清爽与干净提交历史；有原始对话作为兜底检索层后，`recent/` 流水与整理报告只会制造同步噪音。
- **弃选**：单仓混存原始对话；保留 `recent/` 与后台定时整理流程。

## 3. 扁平 `pages/<slug>.md` 与三键常青手册模型
- **决定**：所有细节页平铺于 `memory/pages/`，页头仅保留 `title`、`summary`、`updated` 三键（`title` 与 `summary` 为必填单行，`updated` 为 `YYYY-MM-DD`，正文须非空），移除 `type`、`tags`、`verified`、`supersedes`、`deprecated` 与 `## Sources`；过时页面直接就地修改或删除文件（历史留存在 Git 与 `raw/`）。
- **理由**：个人手册库规模下，多字段分类、标签与废弃状态机带来的维护摩擦远大于收益；简明 `summary` 既服务 `page list` / `ws show` 快速扫览，又直接作为检索上下文前缀提升召回质量。
- **弃选**：维护六键知识图谱与 `deprecated` / `supersedes` 软废弃链；按专题分目录存放或为 Page 加主线外键字段。

## 4. Persona 极简化：直接编辑 `persona.md` 与单层 `tacit persona <domain>`
- **决定**：取消条目短码与字数/条数硬限制，保留 `{machine,client|client}` 复合过滤；退役 `candidates.md` 两阶段审批流与 Persona 规则查重；CLI 仅保留按需过滤单个领域的只读命令 `tacit persona <domain> [--client <name>]`，`persona.md` 的增删改交由 Agent 在用户同意后使用原生文件工具直接编辑（由 `tacit guide` 离线输出本机 `memory/` 根目录绝对路径与格式规范，配合 `tacit check` 校验与文件监听 5 秒静默自动热刷新托管区块与提交）。
- **理由**：全局四节常驻上下文、Domain 条目精简，服务端规则查重与异步候选队列弊大于利且显著增加 Agent 判断心智；单层只读命令避免暗示写入子命令，原生文件编辑叠加现有文件监听即可闭环。
- **弃选**：继续维护 `candidates.md` 审批流与 `tacit review`；为 Persona 设计结构化 CLI 增删改子命令；在托管区块内直接塞入本地文件路径。

## 5. 独立 Pages/Raw 双管道检索，单次决策精排与精简卡片输出
- **决定**：拆分原混池 `tacit search` 为对称的 `tacit page search`（`POST /api/pages/search`）与 `tacit raw search`（`POST /api/raw/search`）；Pages 检索在索引与向量编码中拼接 `title` + `summary` 上下文前缀，经 FTS5 + Embedding RRF 召回至多 16 篇纯 Pages 候选（不做 `[[slug]]` 自动扩池），交由决策模型一次性完成精排、自适应条数筛选（`P >= 0.01`，超限提示）与弃答（默认 `abstainThreshold = 0.85`），并输出带相对路径与 1-based 切块行号 `pages/<slug>.md#L<from>-<to>`、约 240 字单行 `Match:` 窗口及有效 `Links:` 提示的精简卡片；`ws show` 自动展开正文引用的 `[[slug]]` 页面摘要。
- **理由**：Pages 与 Raw 的信噪比和阅读方式截然不同，分管道让 Agent 先查精炼手册、未命中再按需翻原始对话，互不挤占候选名额；精简卡片配行号方便 Agent 按需直接读取原文件对应行段，避免大块正文刷爆上下文；继续保留决策模型免去额外维护 Reranker 且保留高精度排序与干净弃答。
- **弃选**：继续维持 Pages + Raw 混池检索与 1-hop 图扩池；输出整块原文或本机绝对路径；移除决策模型或引入 Rust/外部分词依赖。

## 6. Pages 全面回归原生文件编辑，移除写前查重守门员
- **决定**：移除全部 Page 写入/历史 CLI 与 HTTP 端点（`page new/update/corroborate/supersede/history/get`）、`Gatekeeper` 与 `PageEdit`；Agent 直接通过原生文件工具增删改 `pages/<slug>.md`，改前自行用 `tacit page search/list` 避免重复，改后跑 `tacit check`（含格式、双目录死链与高置信度秘钥校验），后台文件监听自动刷新索引、补向量、提交与推送；`MemoryWrites` 仅保留不依赖辅助模型的 Workstream 原子写入（解除 `ws` 写的模型门控）。
- **理由**：现代 AI Agent 的原生文件读写远比拼装复杂 CLI `--body`/`--file` 参数可靠且无转义损耗；移除服务端写前查重与多套 Page 写端点显著收窄代码面，与 `persona.md` 的编辑范式保持统一。
- **弃选**：继续维护服务端 `Gatekeeper` 与多子命令 Page 写入接口；为 Pages 保留极薄的 `page new` / `page delete` 包装命令。

## 7. 原生系统 `git` + `origin` 单一远端 + 服务写入重放
- **决定**：远端唯一来源为各仓原生 Git `origin`；外部调用 `git` CLI，拉取冲突时优先从 `WriteJournal` 在远端之上重放未推送的服务写入，手改冲突则暂停交回原生 `git`。
- **理由**：避免 `config.yaml` 与 `.git/config` 漂移，复用本机 SSH/HTTPS 凭据且保持二进制轻巧；服务写入重放可自动消化绝大多数并发追加冲突。
- **弃选**：在 `config.yaml` 冗余配置远端；引入 `LibGit2Sharp`；内置强制覆盖选边向导。

## 8. 个人私网开箱即用：去登录密码、去内置备份、进程内整体重启
- **决定**：监听 `0.0.0.0` 但按直连源 IP 仅服务回环与私网；移除登录密码、内置 zip/WebDAV 备份与热重载状态机；允许模型留空启动以便在网页配置并进程内整体重启生效（`config.yaml` 只落盘非默认差值）。
- **理由**：双私有 Git 仓与私网已覆盖容灾与隔离需求，删去冗余子系统大幅降低故障面；秒级整体重启比逐项热重载更简单可靠，模型可后填解决首次启动死锁。
- **弃选**：仅监听回环；保留 Cookie 登录、WebDAV 备份与配置原文编辑模板。

## 9. 全英文结构词与单一内置文案
- **决定**：Markdown 结构标题、页头键名、托管区块、CLI 帮助、决策指令与日志统一使用英文，移除 `language` 配置与外部 `prompts/` 目录；记忆正文由用户自由使用任意语言。
- **理由**：消除双语模板同步负担与自定义提示词破坏模型契约的风险，跨语言 Agent 读取更稳定。
- **弃选**：按配置动态切换双语结构词与外部提示词覆盖目录。
