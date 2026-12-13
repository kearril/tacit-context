# TacitContext 系统设计

本文档描述 TacitContext 的核心工程架构与子系统不变量：四层数据模型、独立双管道检索、原生编辑与主线写入事务、双仓 Git 同步重放、原始对话采集、托管区块注入以及安全模型。架构取舍见 [`decisions.md`](decisions.md)，文件格式、配置表与运维操作见 [`context-files.md`](context-files.md)、[`configuration.md`](configuration.md) 与 [`operations.md`](operations.md)。

## 1. 架构边界与四层数据模型

TacitContext 是围绕人本身、跨客户端与跨设备的本地个人上下文层。所有持久化真相源仅存于两个独立私有 Git 仓库（`context/` 与 `raw/`），本地 SQLite 派生索引（`cache/index.db`）与独立本机水位线库（`state/capture.db`）严格分家，重建索引绝不丢失采集进度。

| 层级 | 真相源 | 核心不变量 | 进入上下文方式 |
| :--- | :--- | :--- | :--- |
| **Persona** | `context/persona.md` | 四固定节（`Must` / `Defaults` / `About me` / `Capabilities`）+ 按需 `Domain`；支持 `{machine,client\|client}` 过滤 | 过滤后注入托管区块；`Domain` 仅注触发器，正文按需经 `tacit persona` 读取 |
| **Workstreams** | `context/workstreams/<slug>.md` | `status` 取 `active \| paused \| done`；`## Log` 滚动保留最近 4 条；正文 `[[slug]]` 在 `ws show` 中自动展开引用页摘要 | `active` 主线单行摘要注入托管区块；全文与引用页摘要按需经 `tacit ws show` 读取 |
| **Pages** | `context/pages/<slug>.md` | 扁平常青手册；页头仅含 `title`、`summary`、`updated` 三键且正文非空；直接就地修改或删除文件 | 不注入；经独立 Pages 管道按需检索（`tacit page search` / `tacit page list`），返回相对路径与切块行号 |
| **Transcripts** | `raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl` | 经外部采集插件提取并由宿主强制脱敏的 4-role 纯文本归档，只追加/原位更新不手改 | 不注入；经独立 Raw 管道按需检索（`tacit raw search`）与可读对话渲染（`tacit raw show`），返回精确行号引用 `raw:<id>#L<from>-<to>` |

**明确不做的事**：不运行后台生成式 LLM 抽取或改写上下文；不做人格注入；不维护 MCP 服务端或客户端 Skill 链接；不做 `cwd` 到 Workstream 的自动映射；Web 上下文浏览页保持只读（正文编辑交给本地编辑器或 Agent 原生文件工具）。

## 2. 独立双管道混合检索（Independent Pages & Raw Retrieval）

Pages 与 Transcripts 使用互不干扰的两条独立检索入口（`POST /api/pages/search` / `tacit page search` 与 `POST /api/raw/search` / `tacit raw search`），各自在本地单进程内完成混合召回，再交由概率型决策模型一次性精排与弃答：

```mermaid
flowchart LR
    QP["Pages Query"] --> EmbP["Embedding"]
    QP --> FTSP["Pages FTS5 (title + summary + chunk)"]
    EmbP --> VecP["Pages SIMD Cosine"]
    FTSP & VecP --> PoolP["Pages RRF Top-30<br>Best chunk / page · ≤ 16"]
    PoolP --> GateP["1 次 17 选 1 决策精排<br>(≤16 完整切块 + none)"]
    GateP --> OutP["P(none) < 0.85 且 P ≥ 0.01<br>精简命中卡片 + 截断提示"]

    QR["Raw Query + SQL 预过滤<br>(machine / client / cwd / since / until)"] --> Fast{"--fast ?"}
    Fast -->|是（零模型调用）| FTSFast["SQL 窗口按会话取最佳 BM25"]
    Fast -->|否| EmbR["Embedding"]
    Fast -->|否| FTSR["Raw FTS5（对话 + ≤250字去重工具）"]
    EmbR --> VecR["Raw SIMD Cosine（纯对话向量）"]
    FTSR & VecR --> PoolR["Raw RRF Top-30<br>Best chunk / session · ≤ 16"]
    PoolR --> GateR["1 次 17 选 1 决策精排<br>(带真实本地日期 + 时序偏好指令)"]
    GateR & FTSFast --> OutR["精简命中卡片 (320 字 Match:)<br>raw:<id>#L<from>-<to>"]
```

1. **切块三路分离与 `raw_sessions` 元数据表（`SearchIndex` / `Chunker`）**：
   - `SearchIndex`（schema `v2-4`）显式禁用连接池（`Pooling=False`），启动时执行 `PRAGMA quick_check`，版本不符或损坏自动删库重建；新增 8 列 `raw_sessions(id, machine, client, cwd, title, started, ended, entries)` 表供 `raw list` 毫秒查询与 `raw search` SQL 前置过滤；所有改写 `raw/` 的服务入口在返回前**同步**刷新 Raw 索引（仅向量补齐与远端推送异步），杜绝扫描后立即查询读到旧数据。
   - Pages 总长 `≤ 2000` 字符保持单块不拆，超长按二级小节与段落切分，所有切块均精确记录在原 `.md` 文件中的 1-based 正文起止行号 `#L<from>-<to>`；FTS5（经 `IndexText` 对英文与中文双字切分）与向量编码均自动拼接 `title` + `summary` 上下文前缀；
   - Transcripts 跳过首行 `meta`，按 `~1200` 字符对话轮次窗口切分（仅结转 1 轮 `≤ 300` 字符纯对话 overlap，首尾连续工具自动附着到相邻对话块，**绝不产出纯工具块**），实现三路分离：
     - **`chunks.text`（展示与裁判）**：保留对话原文，连续 `tool` 行折叠合并为 `[1 tool]` / `[N tools]`；
     - **`chunks.embed`（语义向量）**：`title (project)` 上下文前缀 + 纯对话正文（不含工具摘要、占位符与日期）；
     - **`chunks_fts.content`（全文索引）**：在 `chunks.embed` 后轻附本块去重并封顶 `250` 字符的工具摘要，使命令与文件名可被词法召回且不污染向量。
2. **双管道严格隔离、SQL 前置过滤与 `--fast` 快搜**：
   - Pages 检索仅扫描 `layer = 'page'`；Raw 检索先对 `raw_sessions` 执行 `machine` / `client` / `cwd`（不区分大小写子串、`\` 归一化且无通配符误匹配）/ `since` / `until`（`YYYY-MM-DD` 或 `<n>h`/`<n>d`/`<n>w`，按服务本地时区转定宽 UTC 并过滤 `ended <> ''`）SQL 前置过滤；过滤后无候选会话时直接短路返回 `No relevant context.`（零模型调用、零降级提示）。
   - Raw `--fast`（`fast: true`）跳过 `RequireModels()` 门控与全部模型调用，在 SQL 层用窗口函数按会话取最佳 BM25 切块（不受 30 块上限截断），返回精确 `totalMatches` 且 `probability` 为 `null`。
   - 完整管道每侧 FTS5 与零拷贝 SIMD 余弦扫描各取前 `30` 条按 RRF（`k = 60`，不做数学时间衰减）融合，每个来源保留最高分切块，取至多 `16` 条候选；Pages 不做 `[[slug]]` 自动扩池；候选池为空时直接跳过决策模型调用。
3. **单次决策精排与跨时间判断**：将至多 `16` 条候选与 `none` 拼成一次 `choice` 请求（单次尝试超时 15 秒，429/5xx/网络错误短重试）：
   - Page 选项保留 `[page <slug>]` 前缀并拼接 `title`、`summary` 与完整切块正文；
   - Raw 选项头部附服务本地时区真实日期（单日 `YYYY-MM-DD` 或跨天 `YYYY-MM-DD..YYYY-MM-DD`）、`<machine>/<client>`、可选项目名与标题，正文为折叠工具后的 `chunks.text`，并使用 Raw 专属时序指令（同一主题较新日期推翻旧结论时优先参考较新日期）；
   - `P(none) >= retrieval.abstainThreshold`（默认 `0.85`）：整体弃答返回 `No relevant context.`；
   - 否则保留所有 `P(o_i) >= 0.01` 的相关条目按概率降序取最多 `limit` 条（未传 `--limit` 时取 `retrieval.topK`，默认 `5`）；满足条件的匹配总数超过 `limit` 时末尾追加 `Showing <shown> of <total> matches (use --limit to see more).`。
4. **精简命中卡片与可读对话阅读**：
   - **Pages 卡片**：`<序号>. pages/<slug>.md#L<from>-<to>  (<updated>)  <title>`、`Summary:`、`Match:`（单行约 `240` 字符）与可选 `Links:`；
   - **Raw 卡片**：`<序号>. raw:<id>#L<from>-<to>  (<date> · <project>)  <title>` 与 `Match:`（单行约 `320` 字符，前置导语约 `100` 字符）；
   - **`tacit raw show`**：按行区间（`#L<from>-<to>`、`--from`/`--to`/`--limit`/`--tail`）将 JSONL 反序列化为还原真实换行与 Markdown 的干净对话文本，顶行展示文件级项目与标题，跳过 `meta` 行，默认将连续工具折叠为 `[L<a>-L<b>: <N> tools — pass --tools to expand]`（`--tools` 展开）。
5. **配置门控与正交运行时降级**：完整检索端点在配置层要求配齐 Embedding 与 Decision 模型（缺配返 HTTP `503`；Raw `--fast` 跳过此门控）；配齐后运行时若嵌入模型失败则退化纯 FTS5 并附 `Note: full-text only (embedding model unavailable).`，若决策模型失败则按 RRF 顺序返回并附 `Note: unranked (decision model unavailable).`。多条末尾提示固定按 `Showing ...` → `Note: full-text only ...` → `Note: unranked ...` 输出。

## 3. 原生文件编辑与主线写入事务

TacitContext 区分「文档型上下文」与「结构化主线」两条写入路径：

- **Persona 与 Pages 原生文件编辑**：`persona.md` 与 `pages/<slug>.md` 不经服务写入 API，用户或 Agent 直接用编辑器或原生文件工具增删改（本机 `context/` 根目录路径与格式由离线 `tacit guide` 给出；过时 Page 直接就地更新或删除，历史留存在 Git 与 `raw/`）。
  - 改完后运行 `tacit check` 离线校验格式（`title` / `summary` 必填单行、`updated` 日期、正文非空、禁止已退役旧键）、`pages/*.md` 与 `workstreams/*.md` 的 `[[slug]]` 死链，以及**高置信度秘钥检查**（API Key 前缀、GitHub/AWS/服务 Token、JWT、PEM 私钥、URL 账密、Bearer Token）。
  - 后台 `FileSystemWatcher` 忽略编辑器临时/交换文件，在 `context/` 静默 **5 秒**后按文件逐个提交为 `manual: <path>`，自动增量更新索引、补算向量、刷新托管区块并异步推送。
- **Workstreams 原子写入（`ContextWrites`）**：`tacit ws new` / `tacit ws update`（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）不依赖任何辅助模型，在 `context/` 串行锁内完成在线预拉取、`CredentialCheck` 凭据硬检测（确认误报可传 `--confirm-no-secret`）、UTF-8 无 BOM / LF 原子写盘与单次 Git 提交（附带 `Tacit-Op` trailer 并记入 `WriteJournal`）。低频精修主线或维护自定义小节同样可直接编辑 `workstreams/<slug>.md` 后跑 `tacit check`。

## 4. 双仓 Git 同步与冲突重放机制（Dual-Repo Sync & Replay）

`context/` 与 `raw/` 各自独立维护串行同步锁，外部调用系统 `git` CLI（强制 `-c core.autocrlf=false`、`-c core.quotepath=off`、`BatchMode=yes` 与超时保护），仓库远端唯一来源是各自的 Git `origin`：

- **离线容错与 `WriteJournal`**：远端不可达时标为 `offline`，服务照常本地提交（先提交挂起手改，再提交本次写入），所有服务提交附带 `Tacit-Op` trailer 并记入本地 `state/journal-context.json`（无 `origin` 的纯本地仓自动清空 journal）。
- **冲突自动重放**：拉取 rebase 发生冲突时，若可先干净重放手改提交，服务将远端作为新基线，从 `WriteJournal` 顺序重放未推送的服务写入（仍执行凭据检测；已退役的历史 journal 操作静默跳过），并将被替换的旧提交保存在 `refs/tacit/replayed` 防意外丢失；基于 `Tacit-Op` trailer 识别已提交记录，原生 `git pull --rebase` 不会触发重复重放。
- **手改冲突暂停**：当手改提交本身与远端冲突，或仓库存在 `.git/index.lock`、未完成 rebase/merge、游离 HEAD 时，暂停该仓自动同步并写入 `state/sync-<repo>-paused.txt`，等待人工用原生 `git` 解完后跑 `tacit sync` 恢复。

## 5. 全员插件化原始对话采集与维护（Pluginized Transcript Capture & Maintenance）

后台服务按 `raw.scanMinutes` 定时触发采集（`tacit raw scan [--client] [--force] [--rescan] [--dry-run]` 可即时触发；协议细则见 [`capture-plugins.md`](capture-plugins.md)）：

1. **源级单次调用外部插件协议**：核心不包含任何内置客户端解析器。每次扫描对每个配了 `clients[].capture` 的客户端启动 1 次无 Shell 子进程（默认超时 60s，超时/取消杀整棵子进程树，默认补 `PYTHONUTF8=1`），经 `stdin` 传入 `version=1`、`client`、`machine`、`sessionsDir`、`idleMinutes`、`force`、`known`，并发读取 `stdout` NDJSON 事件（`session` / `skip` / `waiting`）与 `stderr`。插件全权负责数据源发现、子代理排除、噪音清洗与采集粒度。
2. **单端原子容错与宿主安全底线**：仅插件退出码为 `0` 时提交该端结果（失败丢弃该端部分输出并在 `clients[].error` 汇报，不阻塞其他端）；宿主强制校验安全单段 `id` 与至少 1 条对话消息，对全部 `meta`、`text`、`summary` 执行 `Redaction.Apply` 脱敏，将 `cwd` 缩为 `~`，单行截断 `title` 与 `tool.summary` 至 `160` 字符，归一化时间戳为定宽 UTC ISO-8601。
3. **独立水位线库 `state/capture.db`**：水位线以 4 列 SQLite 表 `capture_marks(client, key, cursor, output)` 存于 `state/capture.db`（与 `cache/index.db` 彻底隔离，`tacit reindex` 绝不触碰）。首次按首条消息定月落盘并仅凭表内同端其他 `key` 判重名碰撞，已有非空 `output` 时原位更新（含 `--rescan` 跨月续聊）；SHA-256 幂等比对后先提交本机 Git，再批量写回 `capture.db`，最后同步刷新 `SearchIndex`。
4. **本机范围清理（`tacit raw clear`）**：严格限定操作本机 `raw/<this-machine>/`（支持单场 `<id>`、单端 `--client <name>` 或本机全部，需显式 `--yes` 确认）。删单场时在 `capture.db` 中置空 `output` 并保留 `cursor` 防止普通扫描复活旧会话；删单端或全部时清理对应水位线与空目录，安全提交 Git 删除变更并同步刷新 `SearchIndex`，绝不影响他机归档。

## 6. 上下文托管区块注入（Managed Block Injection）

服务按 `config.yaml` 中每个客户端（`name` + `contextFile`，禁止多个客户端共用同一文件）独立渲染 `<!-- tacit:begin ... -->` 至 `<!-- tacit:end -->` 区块：

- 区块外手写内容字节级保留，仅当渲染输出变化时写盘，目标文件不存在时自动创建。
- 渲染内容统一使用英文结构词，依次包含：本机标识、经当前机器名与客户端名 `{expr}` 过滤并剥离前缀后的 Persona 四节、过滤后非空的 `Domain` 触发器列表（命令提示为 `tacit persona <domain> --client <name>`）、所有 `active` 主线单行索引（命令提示为 `tacit ws show <name>`），以及 `Context` 节中的精炼检索范式与只读/写作引导（引导用具体问题或关键标识检索、`raw search` 优先使用过滤参数或 `--fast`，并列出 `page list` / `raw list` / `raw show`，不再重复 `ws show`/`persona`，不在托管区块输出破坏性维护命令或本地路径，写前由 `tacit guide` 提供本机 `context/` 根目录实际路径、完整检索提示与格式规范）。
- `raw/` 永不注入托管区块。

## 7. 安全模型与网络边界（Security Model）

TacitContext 面向单用户本机或受信任私网（局域网 / Tailscale），不设登录密码鉴权：

- **直连私网白名单**：监听 `0.0.0.0:<port>`，严格基于直连套接字对端 IP 放行回环、`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`、`fe80::/10`，其余一律返回 `403 ApiSourceRefused`。不读取 `X-Forwarded-For`，禁止置于反向代理或公网负载均衡之后。
- **CSRF、DNS 重绑定与路径边界**：所有 `/api/*` 与 `/ui/*` 请求校验 `Origin` 同源与 `Host`（回环地址、直连 IP、本机名含 `.local` / `.ts.net` 或 `server.allowedHosts`）；所有 `POST` / `PUT` 强制 `Content-Type: application/json`；所有 slug 与相对路径读取拒绝目录穿越。
- **密钥与配置隔离**：`GET /api/settings` 永不回显 `apiKey` 明文（附 `Cache-Control: no-store`），环境变量密钥不可经网页修改；模型未配置时允许启动以便前往设置页填写，期间检索端点返回 `503 ModelsNotConfigured`，主线写入与只读接口不受影响。
- **Web 界面边界**：托管于 `/ui`（仅响应 `GET`/`HEAD`），定位为桌面优先的只读白盒浏览器与轻量控制台——左侧固定导航平铺概览、四层上下文（`Persona`、`Workstreams`、`Pages`、`Raw`）、设置（配置与日志）及关于页；支持列表本地即时过滤、主线状态切换、配置保存、探活与常用运维动作（同步、重建索引、扫描/清空原始会话与进程内重启）；语义检索能力由 CLI/Agent 经 `/api/pages/search` 与 `/api/raw/search` 调用。
