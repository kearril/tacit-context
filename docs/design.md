# TacitContext 系统设计

本文档从系统核心设计的角度阐述 TacitContext 的问题域、数据模型、检索与注入机制、同步一致性及安全边界。配置项、文件格式速查与运维操作见 [`operations.md`](operations.md)，外部采集插件协议见 [`capture-plugins.md`](capture-plugins.md)，实测检索与性能基线见 [`benchmarks.md`](benchmarks.md)。

## 1. 核心理念与系统边界

TacitContext 是一个围绕**人本身**、跨客户端与跨设备的本地白盒个人上下文层。系统建立在六条核心设计原则之上：

- **上下文归属个人，而非单一客户端或代码仓**：把长期偏好、持续主线、常青手册与原始对话抽离为独立资产，在任意客户端与多台设备间共享，不绑定特定厂商或仓库目录。
- **白盒可读，纯文本为唯一真相源**：全部持久化内容以标准 Markdown 和脱敏 JSONL 存于本地私有 Git 仓库，随时可用任意文本编辑器查看和修正；所有派生索引与本机状态均与真相源隔离。
- **零后台生成式 LLM**：不在后台偷偷总结、抽取或改写用户上下文，既避免黑盒污染，也消除隐性对话 Token 成本。系统仅在按需检索时调用轻量的嵌入模型与概率型决策模型。
- **纯 CLI + 托管区块，零协议粘合**：不维护 MCP 服务端或客户端 Skill 符号链接。常驻上下文经托管区块注入各客户端上下文文件，按需读写与检索通过统一 CLI 完成。
- **个人级尺度与精简维护**：面向单人规模的长期上下文（通常为数十篇人工精选 Pages、若干活跃主线与数千至数万条原始对话），依靠原生文件编辑、对话协作与 `tacit check` 确定性校验保持精炼。
- **Web 控制台定位**：Web 界面定位为桌面优先的只读白盒浏览器与轻量运维控制台；正文编辑交由本地编辑器或 Agent 原生文件工具完成，Web 端负责只读浏览（含 Pages 主线筛选与双向链接跳转）、主线状态切换、配置编辑与模型探活、日志查看及常用运维动作。

## 2. 四层上下文模型与双仓存储

系统将持久化真相源拆分为两个独立私有 Git 仓库——提炼层 `context/` 与原始归档层 `raw/`，并在其上划分为四个职责正交的层级：

```mermaid
flowchart LR
    Agent["AI Agent"] <-->|托管区块投影| ClientCtx["客户端上下文文件"]
    Agent -->|原生文件编辑| ContextRepo[("context/ (Git)<br>Persona · Workstreams · Pages")]
    Agent -->|只读浏览与 Raw 检索| Service["TacitContext 本地服务"]
    Service -->|文件监听提交 + 状态切换| ContextRepo
    Plugins["外部采集插件"] -->|NDJSON + 宿主脱敏| Service
    Service -->|归档提交| RawRepo[("raw/ (Git)<br>Transcripts")]
    RawRepo -->|增量同步| Index[("cache/index.db<br>可删重建 Raw 派生索引")]
    Index -->|Raw 语义与词法检索| Service
    Service <-->|私网 HTTP| Web["Web 控制台 (/ui)"]
```

| 层级 | 所属仓库 | 职责定位 | 写入路径 | 进入 Agent 上下文的方式 |
| :--- | :--- | :--- | :--- | :--- |
| **Persona** | `context/` | 个人长期红线、默认偏好、背景、本机工具与按场景触发的领域规则 | 用户或 Agent 原生文件编辑 + `tacit check` | 按当前机器与客户端过滤后常驻托管区块；`Domain` 仅注入触发器，正文按需经 `tacit persona` 加载 |
| **Workstreams** | `context/` | 持续推进事务的背景、约定、当前状态与滚动 4 条交接日志 | 用户或 Agent 原生文件编辑 + `tacit check`（Web 端可切 `status`） | `active` 主线的一行摘要常驻托管区块；进入事务时经 `tacit ws show` 读取状态、摘要、交接与关联 Page 摘要 |
| **Pages** | `context/` | 扁平存放的常青手册与知识卡片（三键页头 + `[[slug]]` 互链） | 用户或 Agent 原生文件编辑 + `tacit check` | 不注入；按需经 `tacit page list` 查看主线折叠汇总与独立页（`--ws` 展开单主线、`--all` 扁平去重展开全量），再用 `tacit page show <slug>` 阅读正文及双向链接 |
| **Transcripts** | `raw/` | 跨客户端、跨设备自动采集并强制脱敏的 4-role 原始主对话归档 | 外部插件采集 + 宿主校验脱敏落盘 | 永不注入；按需经 Raw 语义检索（`tacit raw search`）、零模型词法查找（`tacit raw find`）与可读对话渲染（`tacit raw show`） |

**统一原生写入与权限边界**：
- **`context/` 三层统一为原生文件编辑 + 只读 CLI**：`persona.md`、`workstreams/` 与 `pages/` 全部由用户或 Agent 用原生文件工具直接编辑，改后由 `tacit check` 做格式、死链与 `{expr}` 标签校验；后台 `FileSystemWatcher` 在静默 5 秒后自动逐文件提交并推送。`persona.md` 与 `workstreams/` 变更同步刷新托管区块；`pages/` 变更仅提交并推送，不触碰托管区块和检索索引。CLI 对 `context/` 保持完全只读；Web 控制台仅额外提供 `PUT /api/workstreams/{name}/status` 轻量状态切换入口（在仓级锁内保留页头其余字段与正文原样、原子写盘、单次提交、同步刷新托管区块并异步推送）。
- **Agent 写入权限与确认边界**（完整规范以 `tacit docs how-to-write` 与 [`AgentGuide.cs`](../src/TacitContext.Cli/AgentGuide.cs) 为准）：修改 `persona.md`、新建主线、修改 `config.yaml` 及执行状态变更型服务/仓库/归档命令（如 `init`、`service`、`restart`、`sync`、`reindex`、`raw scan`、`raw clear`）前须经用户要求或同意；已有主线与 `pages/` 允许 Agent 主动沉淀与维护（建页前须先用 `tacit page list --all` 查重、及时补全 `[[slug]]` 互链尤其是挂入相关主线的持久化小节、删页前通过 `tacit page show` 核对反链并清理引用、过时页就地更新或删除并运行 `tacit check`）；所有改动均自动记入独立私有 Git 仓库提交，支持随时审计与回滚。

## 3. 文件直读与 `raw/` 检索管道

`context/` 全量保持纯文件直读、零派生索引：数十篇自带单行 `summary` 的常青笔记默认经 `tacit page list` 折叠汇总主线关联页并展开独立页（`--ws <name>` 展开单主线、`--all` 扁平去重输出全量目录），由主 Agent 直接完成语义路由、选页与查重，再用 `tacit page show <slug>` 沿 `[[slug]]` 出链与反链双向跳转；正文深处的精确标识可由本机文件搜索工具直查 `<context>/pages/`。

派生索引 `cache/index.db` 与双模型检索管道专职服务海量 `raw/` 原始对话（`POST /api/raw/search` 与 `POST /api/raw/find`），在本地单进程内完成「混合召回 → 概率决策门控」两阶段流程：

```mermaid
flowchart LR
    QR["Raw Query + SQL 元数据预过滤"] --> Mode{"raw search / raw find"}
    Mode -->|raw find（零模型）| FTSFind["raw_fts 单块 AND / 双引号短语 + 窗口去重<br>(加权 BM25，命中工具内联 Tool: 行，默认最新排序)"]
    Mode -->|raw search| FTSR["raw_fts<br>(header · dialogue · tools 加权 BM25)"]
    Mode -->|raw search| VecR["Raw SIMD 向量<br>(纯对话 + 局部锚点)"]
    FTSR & VecR --> PoolR["单通道每会话 ≤3 · RRF Top-80 → 受控入池 ≤24"]
    PoolR --> GateR["单次概率多选决策门控<br>(块级日期 · 紧凑工具摘要 · 同源概率求和)"]
    GateR & FTSFind --> OutR["精简卡片 + raw:短句柄#L起-止"]
```

- **切块与索引结构（Schema v3）**：
  - 派生索引（`cache/index.db`）采用嵌入式 SQLite FTS5 与内存零拷贝 SIMD 余弦扫描，仅存储 `raw/` 的 `raw_sessions`、`raw_exchanges`、`chunks`、`raw_fts` 与 `vectors`。启动自检损坏或 Schema 版本不符即自动删库重建；`models.embedding.queryPrefix` 仅在查询侧拼接，文档向量始终编码原文，修改前缀不重算索引。
  - **三栏加权 FTS5**：`raw_fts(header, dialogue, tools)` 对话正文权重高于标题与工具，在词法排序阶段自然让对话正文命中优于工具或标题命中。
  - **Raw 回合感知切块与三路分离**：将 JSONL 按确定性状态机归组为 `user → tools → assistant` 逻辑回合存入 `raw_exchanges`（同步加速 `raw outline` 与 `raw show --around`，文件变更或未索引时安全回退实时扫描）。切块优先打包完整回合；超长回合拆分时续片保留 `assistant:` 角色标识并前置所属 `user` 提问锚点，跨块短追问继承上一回合紧凑尾摘要。展示与裁判文本（`chunks.text`）将连续工具调用折叠为 `[N tools]`；向量文本（`chunks.embed`）剥离工具噪音，仅首块附会话 `title`，后续块仅附 `project` 与块内锚点；去重采样后的工具文本存入 `chunks.tool_text` 并进入 `raw_fts.tools`，绝不产出纯工具块。每个切块持久化精确 UTC 时间戳 `ts_from`/`ts_to`，用于卡片与裁判头的块级本地日期展示。
  - **短句柄与双轨解析**：`raw_sessions` 存储 `SHA256(canonical_id)`（`id_hash`）与区间过滤元数据（`since`/`until` 按会话区间 `[started, ended]` 与目标区间相交判定）。默认展示 8 位小写 hex 短句柄（`raw:<hash8>`，前缀碰撞时自动延长至最短唯一前缀），相关 CLI 与 HTTP API 同时接受 `>=6` 位 hex 短前缀与完整 4 段 canonical 路径；格式非法或不支持的 `#L` 片段返回 `400 Bad Request`（CLI 本地拦截返回退出码 `2`），合法但不存在返回 `404 Not Found`，歧义前缀返回 `409 Conflict` 并列出候选更长唯一前缀、日期与标题。
- **单次概率多选门控、受控多块入池与时间演进**：
  - 词法（`raw_fts`）与向量两通道各自对单会话施加块数软上限后做 RRF 融合；送检池共 24 槽位，按“异源保底 + 同源二块扩充”填装——先按 RRF 顺序保底装入至多 16 个不同会话的 Top-1 切块，剩余槽位回填已入选会话的非强重叠第 2 块（每会话至多 2 块），仍有空槽则继续补入后续异源会话，最终按原 RRF 顺序送检。每个选项头部附切块级本地真实日期，正文首个 `[N tools]` 占位符展开为紧凑行动摘要，并配合时序偏好指令由决策模型判断新旧结论更替。
  - **弃答与同源概率归并**：`P(none) >= retrieval.abstainThreshold`（默认 `0.85`）时整体弃答；未弃答时，按会话将同源多块的互斥 Softmax 概率求和参与过滤与降序排序（每张卡片仍唯一对应一个会话）。卡片主行号与 `Match:` 取该会话单块概率最高者（长块 320 字预览按自然语言多词最密滑窗定位）；若同会话第 2 块相关度达到门槛且行号区间不同，卡片附注次级定位线索（`Also: #L起-止`，JSON 同步提供可选 `secondaryRange`）。`raw search` 卡片元信息首位透出基于会话总概率的整数置信百分比（决策降级时按会话去重返回并省略百分比）。
- **零模型词法查找、渐进式精读与正交降级**：
  - `tacit raw find`（`POST /api/raw/find`）跳过嵌入与决策模型，在 SQL 层按单切块默认 `AND`（支持成对双引号短语、未加引号的 ASCII 词尾前缀通配 `prefix*`、3 字以上中文相邻短语与 `--any` 切 `OR`）检索 `raw_fts`。工具行命中全部查询子句，或补足标题/对话未命中的子句时，卡片内联显示 `Tool: <命中工具行>`（JSON 同步返回 `matchedTool`，正文无字面命中时仅在命中工具行时锚向 `[N tools]`）。跨会话检索按会话去重并附注同会话额外命中数（`+N more in session` / `sessionHits`），同会话选块取加权 BM25 最优块，会话间默认按最近活跃时间倒序（`--sort relevance` 切 BM25）。单会话内定位使用 `tacit raw locate <id> <query>`（`POST /api/raw/locate`），关闭去重并按行号升序（或 `--sort relevance` 按 BM25）列出命中切块，顶部输出单行会话头（JSON 返回可选 `session` 字段），条目保留完整 `raw:<hash8>#L起-止` 句柄且仅在跨日块日期与会话头不同时附注日期。
  - `tacit raw outline <id>`（`GET /api/raw/outline`）以零 LLM 确定性方式按逻辑回合输出会话目录（超长会话默认省略中间轮次，`--full` 展开全部）。`tacit raw show` 提供渐进式对话精读：CLI 以 `#L<from>[-<to>]` 与 `--tail <n>` 定位行区间、`--around <n>` 围绕目标行区间按逻辑轮次前后扩读并自动跨越密集工具调用行；非 `--json` 渲染层默认折叠连续工具调用并内联去重预览（默认无界翻页时折叠工具行不消耗 50 条非 tool 行额度），同时启用 12,000 字符总预算与 3,500 字符单条消息头尾截断保护（`--full` 关闭字符预算与单条截断而不解除默认 50 行窗口，显式单行 `#L<n>` 自动关闭单条截断）；底层 `GET /api/raw/lines` 始终返回无损原始 JSONL 行并保留 `from` / `to` / `limit` 供 Web 分页使用。
  - `tacit raw search` 支持 0 / 1 / 2 模型渐进运行：未配置嵌入模型或运行时嵌入失败时自动退化为纯 FTS5 召回，未配置决策模型或运行时决策失败时跳过概率门控与弃答、按融合/BM25 顺序返回并省略概率百分比；响应 `notes` 显式区分 `not configured` 与 `unavailable` 降级原因。

## 4. 托管区块多端投影与按需展开

服务按配置中每个客户端的 `name` 与独占 `contextFile`，在文件内维护一对 `<!-- tacit:begin ... -->` / `<!-- tacit:end -->` 托管区块，区块外手写内容字节级保留，仅当内容变化时写盘：

- **单份画像，多端投影**：`persona.md` 中的 `{expr}` 适用标签（支持机器名与客户端名混写，`,` 为 AND、`|` 为 OR 且 `|` 优先）在渲染时求值并剥离前缀，使不同机器与客户端只看到与自身相关的规则。
- **低噪声常驻 + 按需加载**：托管区块仅常驻过滤后的 Persona 四节、非空 `Domain` 触发器列表、`active` 主线一行摘要，以及极简读写/检索/概览引导入口原则；不写入 Pages 列表或数量，编辑 `pages/` 不触发托管区块重写。详细领域规则（`tacit persona <domain>`）、主线全文与引用页摘要（`tacit ws show`）、检索与过滤契约（离线 `tacit docs how-to-search`）、写入格式与权限边界及本机 `context/` 路径（离线 `tacit docs how-to-write`）以及系统概览与日常使用手册（离线 `tacit docs how-to-use`）均按需加载，控制常驻上下文体积。

## 5. 一致性、双仓同步与采集边界

- **衍生缓存与本机状态彻底隔离**：`cache/index.db` 属于纯派生缓存，随时可删库或通过 `tacit reindex` 重建；本机采集水位线独立存于 `state/capture.db`，重建索引绝不丢失采集进度。所有改写 `raw/` 的服务入口在返回前同步刷新 Raw 索引，保证扫描或清理后立即可见。
- **双仓独立 Git 同步**：`context/` 与 `raw/` 各自维护串行同步锁，直接调用原生 `git` CLI 并以各仓 `origin` 为唯一远端来源。离线时照常本地提交，待恢复在线后同步推送；拉取遇 rebase 冲突或存在未完成 Git 操作时安全暂停该仓同步并写入 `state/sync-<repo>-paused.txt`，交由人工用原生 `git` 处理后执行 `tacit sync` 恢复。
- **全员插件化采集与宿主安全底线**：原始对话采集统一通过外部插件（`clients[].capture`）完成。每次采集按客户端启动单次外部子进程，经 `stdin`/`stdout` NDJSON 交换事件并实行**单端原子提交**——仅退出码为 `0` 时落盘，失败隔离不影响其他端。无论插件输出什么，宿主均强制校验合法 `id`、至少 1 条对话、全字段凭据脱敏（脱敏失败时该端本轮不落盘且不推进水位线）、单行截断与 UTC 时间归一化；清理操作（`tacit raw clear`）严格限定本机目录，单删保留 `cursor` 防旧会话复活。

## 6. 私网安全模型与 Web 界面边界

TacitContext 面向单用户本机或受信任私网（局域网 / Tailscale），不设登录密码，通过传输层与内容层双边界守住安全：

- **直连私网白名单**：服务监听 `0.0.0.0:<port>`，严格依据直连套接字对端 IP 仅放行回环与私网段（`127/8`、`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`、`fe80::/10`），不信任 `X-Forwarded-For`，禁止置于反向代理或公网负载均衡之后。
- **请求完整性校验**：全接口校验 `Origin` 同源与 `Host`（防 DNS 重绑定），写请求强制 `Content-Type: application/json`，所有 slug 与路径参数拒绝目录穿越。
- **原始对话脱敏与界面密钥保护**：原始对话落盘前由宿主强制脱敏凭据；设置接口永不回显明文 `apiKey`（附 `Cache-Control: no-store`），环境变量密钥不可经网页修改。
- **配置重载与 Web 边界**：模型允许留空启动以便经 Web 设置页填写；保存后通过进程内整体重启应用磁盘配置（失败自动回退）。`/ui` 提供只读浏览（概览、四层上下文、Pages 主线标签与筛选、Page 详情双向出链/反链跳转、列表本地过滤）、主线状态切换（`PUT /api/workstreams/{name}/status`）、配置编辑/探活、日志查看与常用运维动作（同步、重建索引、扫描/清理原始对话与重启），正文编辑不在 Web 端进行。
