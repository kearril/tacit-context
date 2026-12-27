# TacitContext 系统设计

本文档从系统核心设计的角度阐述 TacitContext 的问题域、数据模型、检索与注入机制、同步一致性及安全边界。配置项、文件格式速查与运维操作见 [`operations.md`](operations.md)，外部采集插件协议见 [`capture-plugins.md`](capture-plugins.md)，实测检索与性能基线见 [`benchmarks.md`](benchmarks.md)。

## 1. 核心理念与系统边界

TacitContext 是一个围绕**人本身**、跨客户端与跨设备的本地白盒个人上下文层。系统建立在六条核心设计原则之上：

- **上下文归属个人，而非单一客户端或代码仓**：把长期偏好、持续主线、常青手册与原始对话抽离为独立资产，在任意客户端与多台设备间共享，不绑定特定厂商或仓库目录。
- **白盒可读，纯文本为唯一真相源**：全部持久化内容以标准 Markdown 和脱敏 JSONL 存于本地私有 Git 仓库，随时可用任意文本编辑器查看和修正；所有派生索引与本机状态均与真相源隔离。
- **零后台生成式 LLM**：不在后台偷偷总结、抽取或改写用户上下文，既避免黑盒污染，也消除隐性对话 Token 成本。系统仅在按需检索时调用轻量的嵌入模型与概率型决策模型。
- **纯 CLI + 托管区块，零协议粘合**：不维护 MCP 服务端或客户端 Skill 符号链接。常驻上下文经托管区块注入各客户端上下文文件，按需读写与检索通过统一 CLI 完成。
- **个人级尺度与精简维护**：面向单人规模的长期上下文（通常为数十篇人工精选 Pages、若干活跃主线与数千至数万条原始对话），依靠原生文件编辑、对话协作与 `tacit check` 确定性校验保持精炼。
- **Web 控制台定位**：Web 界面定位为桌面优先的只读白盒浏览器与轻量运维控制台；正文编辑交由本地编辑器或 Agent 原生文件工具完成，Web 端仅负责只读浏览、主线状态切换、配置编辑与模型探活、日志查看及常用运维动作。

## 2. 四层上下文模型与双仓存储

系统将持久化真相源拆分为两个独立私有 Git 仓库——提炼层 `context/` 与原始归档层 `raw/`，并在其上划分为四个职责正交的层级：

```mermaid
flowchart LR
    Agent["AI Agent"] <-->|托管区块投影| ClientCtx["客户端上下文文件"]
    Agent -->|原生文件编辑| ContextRepo[("context/ (Git)<br>Persona · Workstreams · Pages")]
    Agent -->|CLI 检索与主线写入| Service["TacitContext 本地服务"]
    Service -->|主线事务 + 文件监听提交| ContextRepo
    Plugins["外部采集插件"] -->|NDJSON + 宿主脱敏| Service
    Service -->|归档提交| RawRepo[("raw/ (Git)<br>Transcripts")]
    ContextRepo & RawRepo -->|增量同步| Index[("cache/index.db<br>可删重建派生索引")]
    Index -->|独立 Pages / Raw 检索| Service
    Service <-->|私网 HTTP| Web["Web 控制台 (/ui)"]
```

| 层级 | 所属仓库 | 职责定位 | 写入路径 | 进入 Agent 上下文的方式 |
| :--- | :--- | :--- | :--- | :--- |
| **Persona** | `context/` | 个人长期红线、默认偏好、背景、本机工具与按场景触发的领域规则 | 用户或 Agent 原生文件编辑 + `tacit check` | 按当前机器与客户端过滤后常驻托管区块；`Domain` 仅注入触发器，正文按需经 `tacit persona` 加载 |
| **Workstreams** | `context/` | 持续推进事务的背景、约定、当前状态与滚动 4 条交接日志 | `tacit ws` 原子写入事务（支持原生精修） | `active` 主线的一行摘要常驻托管区块；进入事务时经 `tacit ws show` 读取主线交接与关联 Page 摘要 |
| **Pages** | `context/` | 扁平存放的常青手册与知识卡片（三键页头 + `[[slug]]` 互链） | 用户或 Agent 原生文件编辑 + `tacit check` | 不注入；按需经独立 Pages 管道检索（`tacit page search` / `list`）与整页阅读（`tacit page show`），就地修改或删除 |
| **Transcripts** | `raw/` | 跨客户端、跨设备自动采集并强制脱敏的 4-role 原始主对话归档 | 外部插件采集 + 宿主校验脱敏落盘 | 永不注入；按需经独立 Raw 语义检索（`tacit raw search`）、零模型词法查找（`tacit raw find`）与可读对话渲染（`tacit raw show`） |

**两条写入路径的设计分工与权限边界**：
- **文档型上下文（Persona / Pages）回归原生文件编辑**：现代 Agent 的文件读写比 CLI 参数拼接更可靠且无转义损耗。文件改完由 `tacit check` 做格式与双目录 `[[slug]]` 死链校验；后台 `FileSystemWatcher` 在静默 5 秒后自动逐文件提交、刷新索引、补算向量、热更新托管区块并推送。
- **结构化主线（Workstreams）走服务原子事务**：主线存在多端并发更新和滚动日志裁剪，由 `ContextWrites` 在仓级串行锁内完成预拉取、原子落盘、单次 Git 提交（附带 `Tacit-Op` trailer 记入 `WriteJournal`），且完全不依赖辅助模型。
- **Agent 写入权限与确认边界**（完整规范以 `tacit docs how-to-write` 与 [`AgentGuide.cs`](../src/TacitContext.Cli/AgentGuide.cs) 为准）：修改 `persona.md`、新建主线、修改 `config.yaml` 及执行状态变更型服务/仓库/归档命令（如 `init`、`service`、`restart`、`sync`、`reindex`、`raw scan`、`raw clear`）前须经用户要求或同意；已有主线与 `pages/` 允许 Agent 主动沉淀与维护（建页前须先检索查重、及时补全 `[[slug]]` 互链尤其是挂入相关主线的持久化小节、过时页就地更新或删除并运行 `tacit check`）；所有改动均自动记入独立私有 Git 仓库提交，支持随时审计与回滚。

## 3. 独立双管道检索与概率门控

Pages（短而高密度的常青结论）与 Transcripts（长、含工具调用且随时间演进的对话流）的数据形态截然不同，因此采用完全隔离的两条检索管道（`POST /api/pages/search` 与 `POST /api/raw/search`），各自在本地单进程内完成「混合召回 → 概率决策门控」两阶段流程：

```mermaid
flowchart LR
    QP["Pages Query"] --> FTSP["pages_fts<br>(header · body 加权 BM25)"]
    QP --> VecP["Pages SIMD 向量"]
    FTSP & VecP --> PoolP["RRF Top-30 → 按页去重 ≤16"]
    PoolP --> GateP["单次 17 选 1 决策门控"]
    GateP --> OutP["精简卡片 + 行号与 Links"]

    QR["Raw Query + SQL 元数据预过滤"] --> Mode{"raw search / raw find"}
    Mode -->|raw find（零模型）| FTSFind["raw_fts 单块 AND / 双引号短语 + 窗口去重<br>(加权 BM25，命中工具内联 Tool: 行，默认最新排序)"]
    Mode -->|raw search| FTSR["raw_fts<br>(header · dialogue · tools 加权 BM25)"]
    Mode -->|raw search| VecR["Raw SIMD 向量<br>(纯对话 + 局部锚点)"]
    FTSR & VecR --> PoolR["单通道每会话 ≤3 · RRF Top-80 → 受控入池 ≤24"]
    PoolR --> GateR["单次概率多选决策门控<br>(块级日期 · 紧凑工具摘要 · 同源概率求和)"]
    GateR & FTSFind --> OutR["精简卡片 + raw:短句柄#L起-止"]
```

- **切块与索引分层**：
  - 派生索引（`cache/index.db`）采用嵌入式 SQLite FTS5 与内存零拷贝 SIMD 余弦扫描，启动自检损坏或 Schema 版本不符即自动删库重建；`models.embedding.queryPrefix` 仅在查询侧拼接，文档向量始终编码原文，修改前缀不重算索引。
  - **双表分栏 FTS5**：Pages 与 Raw 分别独立建表为 `pages_fts(header, body)`（原生 `bm25` 列权重 `2.0, 1.0`）与 `raw_fts(header, dialogue, tools)`（列权重 `0.35, 1.0, 0.55`），避免跨层 IDF 干扰，并在词法排序阶段自然让对话正文命中优于工具或标题命中。
  - **Pages 切块**自动拼接 `title` + `summary` 上下文前缀，并精确记录 1-based 原文件行号；检索池严格限定在 `layer = 'page'`。
  - **Raw 回合感知切块与三路分离**：将 JSONL 按确定性状态机归组为 `user → tools → assistant` 逻辑回合存入 `raw_exchanges`（同步加速 `raw outline` 与 `raw show --around`，文件变更或未索引时安全回退实时扫描）。切块优先打包完整回合（目标窗 1,200 字、硬上限 1,600 字）；超长回合拆分时续片保留 `assistant:` 角色标识并前置 ≤240 字所属 `user` 提问锚点，跨块短追问（`user` ≤60 字）继承上一回合紧凑尾摘要。展示与裁判文本（`chunks.text`）将连续工具调用折叠为 `[N tools]`；向量文本（`chunks.embed`）剥离工具噪音，仅首块（`ordinal == 0`）附会话 `title`，后续块仅附 `project` 与块内锚点；去重工具文本（封顶 1,500 字，超长按工具类型确定性轮询采样）存于 `chunks.tool_text` 并进入 `raw_fts.tools`，绝不产出纯工具块。每个切块持久化精确 UTC 时间戳 `ts_from`/`ts_to`，用于卡片与裁判头的块级本地日期展示。
  - **短句柄与双轨解析**：`raw_sessions` 存储 `SHA256(canonical_id)`（`id_hash`）与区间过滤元数据（`since`/`until` 按会话区间 `[started, ended]` 与目标区间相交判定）。默认展示 8 位小写 hex 短句柄（`raw:<hash8>`，前缀碰撞时自动延长至最短唯一前缀），`raw outline`、`raw locate`、`raw show`、`raw clear` 及对应 HTTP API 同时接受 `>=6` 位 hex 短前缀与完整 4 段 canonical 路径，歧义前缀返回 `409 Conflict` 并列出候选更长唯一前缀、日期与标题。
- **单次概率多选门控、受控多块入池与时间演进**：
  - **Pages 管道**：融合前 30 条词法与向量结果（RRF `k = 60`），按页去重取至多 16 条候选，与 `none` 拼成一次 17 选 1 概率多选请求。
  - **Raw 管道**：词法（`raw_fts`）与向量两通道各自按分数对同一会话施加每通道前 3 块的软上限后各取前 80 条做 RRF（`k = 15`）融合；送检池共 24 槽位，按“异源保底 + 同源二块扩充”填装——先按 RRF 顺序保底装入至多 16 个不同会话的 Top-1 切块，剩余槽位回填已入选会话的非强重叠第 2 块（行区间重叠度 `< 50%`，每会话至多 2 块），仍有空槽则继续补入后续异源会话，最终按原 RRF 顺序送检。每个 Raw 选项头部附切块级服务本地真实日期，正文首个 `[N tools]` 占位符展开为封顶 160 字的紧凑行动摘要（`[tools: ...]`），并配合时序偏好指令由决策模型判断新旧结论更替。
  - **弃答与同源概率归并**：`P(none) >= retrieval.abstainThreshold`（默认 `0.85`）时整体弃答；未弃答时，Pages 直接按单块概率过滤与排序，Raw 则按会话将同源多块的互斥 Softmax 概率求和得到会话总概率参与 `>= 0.01` 过滤与降序排序（每张卡片仍唯一对应一个会话）。Raw 卡片主行号与 `Match:` 取该会话单块概率最高者；若同会话第 2 块单项概率 `>= 0.05` 且行号区间不同，卡片附注次级定位线索（`Also: #L起-止`，JSON 同步提供可选 `secondaryRange`）。`raw search` 卡片元信息首位透出基于会话总概率的整数置信百分比（决策降级时按会话去重返回并省略百分比）。
- **零模型词法查找、渐进式精读与正交降级**：
  - `tacit raw find`（`POST /api/raw/find`）跳过嵌入与决策模型，在 SQL 层按单切块默认 `AND`（支持成对双引号短语、未加引号的 ASCII 词尾前缀通配 `prefix*`、3 字以上中文相邻短语与 `--any` 切 `OR`）检索 `raw_fts`。工具行命中全部查询子句，或补足标题/对话未命中的子句时，卡片内联显示 `Tool: <命中工具行>`（JSON 同步返回 `matchedTool`）。跨会话检索按会话去重并附注同会话额外命中数（`+N more in session` / `sessionHits`），同会话选块取加权 BM25 最优块，会话间默认按最近活跃时间倒序（`--sort relevance` 切 BM25）。单会话内定位使用独立的 `tacit raw locate <id> <query>`（`POST /api/raw/locate`，支持短句柄或 canonical 路径），关闭去重并按行号升序（或 `--sort relevance` 按 BM25）列出该会话内命中切块（受 `--limit` 控制，默认 10 条）。
  - `tacit raw outline <id>`（`GET /api/raw/outline`）以零 LLM 确定性方式按逻辑回合输出会话目录（通常以 `user` 开头；无 `user` 的前导 `tool`/`assistant` 行也归为回合；超 40 轮默认展示首 10 轮与尾 20 轮，`--full` 展开全部）。`tacit raw show` 提供渐进式对话精读：`--around <n>` 围绕目标行区间按逻辑轮次前后扩读，自动跨越密集工具调用行；非 `--json` 渲染层默认折叠连续工具调用并内联前 3 条去重摘要预览（默认无界翻页时折叠工具行不消耗 50 行额度），同时启用总计 12,000 字输出预算与单条超 3,500 字头尾截断保护（`--full` 或显式单行 `#L<n>` 关闭单条截断），底层 `GET /api/raw/lines` 始终返回无损原始 JSONL 行。
  - `tacit raw search` 与 `tacit page search` 支持 0 / 1 / 2 模型渐进运行：未配置嵌入模型或运行时嵌入失败时自动退化为纯 FTS5 召回，未配置决策模型或运行时决策失败时跳过概率门控与弃答、按融合/BM25 顺序返回并省略概率百分比；响应 `notes` 显式区分 `not configured` 与 `unavailable` 降级原因。

## 4. 托管区块多端投影与按需展开

服务按配置中每个客户端的 `name` 与独占 `contextFile`，在文件内维护一对 `<!-- tacit:begin ... -->` / `<!-- tacit:end -->` 托管区块，区块外手写内容字节级保留，仅当内容变化时写盘：

- **单份画像，多端投影**：`persona.md` 中的 `{expr}` 适用标签（支持机器名与客户端名混写，`,` 为 AND、`|` 为 OR 且 `|` 优先）在渲染时求值并剥离前缀，使不同机器与客户端只看到与自身相关的规则。
- **低噪声常驻 + 按需加载**：托管区块仅常驻过滤后的 Persona 四节、非空 `Domain` 触发器列表、`active` 主线一行摘要，以及极简读写/检索/概览引导入口原则。详细领域规则（`tacit persona <domain>`）、主线全文与引用页摘要（`tacit ws show`）、检索与过滤契约（离线 `tacit docs how-to-search`）、写入格式与权限边界及本机 `context/` 路径（离线 `tacit docs how-to-write`）以及系统概览与日常使用手册（离线 `tacit docs how-to-use`）均按需加载，控制常驻上下文体积。

## 5. 一致性、双仓同步与采集边界

- **衍生缓存与本机状态彻底隔离**：`cache/index.db` 属于纯派生缓存，随时可删库或通过 `tacit reindex` 重建；本机采集水位线独立存于 `state/capture.db`，重建索引绝不丢失采集进度。所有改写 `raw/` 的服务入口在返回前同步刷新 Raw 索引，保证扫描或清理后立即可见。
- **双仓独立 Git 同步与服务写入重放**：`context/` 与 `raw/` 各自维护串行同步锁，直接调用原生 `git` CLI 并以各仓 `origin` 为唯一远端来源。离线时照常本地提交并将服务写入记入 `state/journal-context.json`；拉取遇 rebase 冲突时，若手改提交无冲突，服务以远端为新基线按 `WriteJournal` 顺序重放未推送的服务写入（旧提交保底留存于 `refs/tacit/replayed`）；手改本身冲突或存在未完成 Git 操作时安全暂停该仓同步，交由人工用原生 `git` 处理。
- **全员插件化采集与宿主安全底线**：原始对话采集统一通过外部插件（`clients[].capture`）完成。每次采集按客户端启动单次外部子进程，经 `stdin`/`stdout` NDJSON 交换事件并实行**单端原子提交**——仅退出码为 `0` 时落盘，失败隔离不影响其他端。无论插件输出什么，宿主均强制校验合法 `id`、至少 1 条对话、全字段凭据脱敏（脱敏失败时该端本轮不落盘且不推进水位线）、单行截断与 UTC 时间归一化；清理操作（`tacit raw clear`）严格限定本机目录，单删保留 `cursor` 防旧会话复活。

## 6. 私网安全模型与 Web 界面边界

TacitContext 面向单用户本机或受信任私网（局域网 / Tailscale），不设登录密码，通过传输层与内容层双边界守住安全：

- **直连私网白名单**：服务监听 `0.0.0.0:<port>`，严格依据直连套接字对端 IP 仅放行回环与私网段（`127/8`、`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`、`fe80::/10`），不信任 `X-Forwarded-For`，禁止置于反向代理或公网负载均衡之后。
- **请求完整性校验**：全接口校验 `Origin` 同源与 `Host`（防 DNS 重绑定），写请求强制 `Content-Type: application/json`，所有 slug 与路径参数拒绝目录穿越。
- **原始对话脱敏与界面密钥保护**：原始对话落盘前由宿主强制脱敏凭据；设置接口永不回显明文 `apiKey`（附 `Cache-Control: no-store`），环境变量密钥不可经网页修改。
- **配置重载与 Web 边界**：模型允许留空启动以便经 Web 设置页填写；保存后通过进程内整体重启应用磁盘配置（失败自动回退）。`/ui` 提供只读浏览（概览与四层上下文 + 列表本地过滤）、主线状态切换、配置编辑/探活、日志查看与常用运维动作（同步、重建索引、扫描/清理原始对话与重启），正文编辑不在 Web 端进行。
