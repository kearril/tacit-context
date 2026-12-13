# TacitMemory 系统设计

本文档描述 TacitMemory 的核心工程架构与子系统不变量：四层数据模型、独立双管道检索、原生编辑与主线写入事务、双仓 Git 同步重放、原始对话采集、托管区块注入以及安全模型。架构取舍见 [`decisions.md`](decisions.md)，文件格式、配置表与运维操作见 [`memory-files.md`](memory-files.md)、[`configuration.md`](configuration.md) 与 [`operations.md`](operations.md)。

## 1. 架构边界与四层数据模型

TacitMemory 是围绕人本身、跨客户端与跨设备的本地个人记忆系统。所有持久化真相源仅存于两个独立私有 Git 仓库（`memory/` 与 `raw/`），本地 SQLite 索引（`cache/index.db`）与水位线（`state/`）均为可重建派生状态。

| 层级 | 真相源 | 核心不变量 | 进入上下文方式 |
| :--- | :--- | :--- | :--- |
| **Persona** | `memory/persona.md` | 四固定节（`Must` / `Defaults` / `About me` / `Capabilities`）+ 按需 `Domain`；支持 `{machine,client\|client}` 过滤 | 过滤后注入托管区块；`Domain` 仅注触发器，正文按需经 `tacit persona` 读取 |
| **Workstreams** | `memory/workstreams/<slug>.md` | `status` 取 `active \| paused \| done`；`## Log` 滚动保留最近 4 条；正文 `[[slug]]` 在 `ws show` 中自动展开引用页摘要 | `active` 主线单行摘要注入托管区块；全文与引用页摘要按需经 `tacit ws show` 读取 |
| **Pages** | `memory/pages/<slug>.md` | 扁平常青手册；页头仅含 `title`、`summary`、`updated` 三键且正文非空；直接就地修改或删除文件 | 不注入；经独立 Pages 管道按需检索（`tacit page search` / `tacit page list`），返回相对路径与切块行号 |
| **Transcripts** | `raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl` | 仅存脱敏主会话文本与单行工具意图，只追加/原位更新不手改 | 不注入；经独立 Raw 管道按需检索（`tacit raw search`），返回精确行号引用 `raw:<id>#L<from>-<to>` |

**明确不做的事**：不运行后台生成式 LLM 抽取或改写记忆；不做人格注入；不维护 MCP 服务端或客户端 Skill 链接；不做 `cwd` 到 Workstream 的自动映射；Web 记忆页保持只读（正文编辑交给本地编辑器或 Agent 原生文件工具）。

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

    QR["Raw Query"] --> EmbR["Embedding"]
    QR --> FTSR["Raw FTS5"]
    EmbR --> VecR["Raw SIMD Cosine"]
    FTSR & VecR --> PoolR["Raw RRF Top-30<br>Best chunk / session · ≤ 16"]
    PoolR --> GateR["1 次 17 选 1 决策精排"]
    GateR --> OutR["原始会话切块 + #L<from>-<to>"]
```

1. **切块与上下文前缀索引（`SearchIndex` / `Chunker`）**：
   - `SearchIndex`（schema `v2-3`）显式禁用连接池（`Pooling=False`），启动时执行 `PRAGMA quick_check`，版本不符或损坏自动删库重建；
   - Pages 总长 `≤ 2000` 字符保持单块不拆，超长按二级小节与段落切分，所有切块均精确记录在原 `.md` 文件中的 1-based 正文起止行号 `#L<from>-<to>`；FTS5（经 `IndexText` 对英文与中文双字切分）与向量编码均自动拼接 `title` + `summary` 上下文前缀；
   - Transcripts 跳过首行 `meta`，按对话轮次窗口切至 `~1200–1500` 字符并记录原 JSONL 起止行号，同时将 `meta.title` 与项目名并入索引文本。
2. **双管道严格隔离与 RRF 融合**：Pages 检索仅扫描 `layer = 'page'`、Raw 检索仅扫描 `layer = 'raw'`；每侧 FTS5 与零拷贝 SIMD 余弦扫描各取前 `30` 条按 RRF 融合，每个来源保留最高分切块，取至多 `16` 条候选；**不做 `[[slug]]` 自动扩池**，避免无关邻页挤占结果席位；候选池为空时直接返回 `No relevant memory.` 并跳过决策模型调用。
3. **单次决策精排与自适应条数**：将至多 `16` 条候选（Page 选项保留 `[page <slug>]` 前缀并拼接 `title`、`summary` 与完整切块正文）与 `none` 拼成一次 `choice` 请求（单次尝试超时 15 秒，429/5xx/网络错误短重试）：
   - `P(none) >= retrieval.abstainThreshold`（默认 `0.85`）：整体弃答返回 `No relevant memory.`；
   - 否则保留所有 `P(o_i) >= 0.01` 的相关条目按概率降序取最多 `limit` 条（未传 `--limit` 时取 `retrieval.topK`，默认 `5`）；当 Pages 满足 `>= 0.01` 的总数超过 `limit` 发生截断时，末尾追加 `Showing <shown> of <total> matches (use --limit to see more).`。
4. **Pages 精简命中卡片**：每条结果按相对路径展示 `<序号>. pages/<slug>.md#L<from>-<to>  (<updated>)  <title>`、`Summary:`、`Match:`（定位查询字面命中处前后截取约 `80 + 160 = 240` 字符并折叠为单行；无字面命中时取切块开头约 240 字符；整块 `≤ 240` 字符完整展示）与可选 `Links:`（去重且排除自引用与死链的关联页相对路径）。
5. **配置门控与正交运行时降级**：检索端点在配置层要求配齐 Embedding 与 Decision 模型（缺配返 HTTP `503` 防静默降质）；配齐后运行时若嵌入模型失败则退化纯 FTS5 并附 `Note: full-text only (embedding model unavailable).`，若决策模型失败则按 RRF 顺序返回并附 `Note: unranked (decision model unavailable).`。多条末尾提示固定按 `Showing ...` → `Note: full-text only ...` → `Note: unranked ...` 输出。

## 3. 原生文件编辑与主线写入事务

TacitMemory 区分「文档型记忆」与「结构化主线」两条写入路径：

- **Persona 与 Pages 原生文件编辑**：`persona.md` 与 `pages/<slug>.md` 不经服务写入 API，用户或 Agent 直接用编辑器或原生文件工具增删改（本机 `memory/` 根目录路径与格式由离线 `tacit guide` 给出；过时 Page 直接就地更新或删除，历史留存在 Git 与 `raw/`）。
  - 改完后运行 `tacit check` 离线校验格式（`title` / `summary` 必填单行、`updated` 日期、正文非空、禁止已退役旧键）、`pages/*.md` 与 `workstreams/*.md` 的 `[[slug]]` 死链，以及**高置信度秘钥检查**（API Key 前缀、GitHub/AWS/服务 Token、JWT、PEM 私钥、URL 账密、Bearer Token）。
  - 后台 `FileSystemWatcher` 忽略编辑器临时/交换文件，在 `memory/` 静默 **5 秒**后按文件逐个提交为 `manual: <path>`，自动增量更新索引、补算向量、刷新托管区块并异步推送。
- **Workstreams 原子写入（`MemoryWrites`）**：`tacit ws new` / `tacit ws update`（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）不依赖任何辅助模型，在 `memory/` 串行锁内完成在线预拉取、`CredentialCheck` 凭据硬检测（确认误报可传 `--confirm-no-secret`）、UTF-8 无 BOM / LF 原子写盘与单次 Git 提交（附带 `Tacit-Op` trailer 并记入 `WriteJournal`）。低频精修主线或维护自定义小节同样可直接编辑 `workstreams/<slug>.md` 后跑 `tacit check`。

## 4. 双仓 Git 同步与冲突重放机制（Dual-Repo Sync & Replay）

`memory/` 与 `raw/` 各自独立维护串行同步锁，外部调用系统 `git` CLI（强制 `-c core.autocrlf=false`、`-c core.quotepath=off`、`BatchMode=yes` 与超时保护），仓库远端唯一来源是各自的 Git `origin`：

- **离线容错与 `WriteJournal`**：远端不可达时标为 `offline`，服务照常本地提交（先提交挂起手改，再提交本次写入），所有服务提交附带 `Tacit-Op` trailer 并记入本地 `state/journal-memory.json`（无 `origin` 的纯本地仓自动清空 journal）。
- **冲突自动重放**：拉取 rebase 发生冲突时，若可先干净重放手改提交，服务将远端作为新基线，从 `WriteJournal` 顺序重放未推送的服务写入（仍执行凭据检测；已退役的历史 journal 操作静默跳过），并将被替换的旧提交保存在 `refs/tacit/replayed` 防意外丢失；基于 `Tacit-Op` trailer 识别已提交记录，原生 `git pull --rebase` 不会触发重复重放。
- **手改冲突暂停**：当手改提交本身与远端冲突，或仓库存在 `.git/index.lock`、未完成 rebase/merge、游离 HEAD 时，暂停该仓自动同步并写入 `state/sync-<repo>-paused.txt`，等待人工用原生 `git` 解完后跑 `tacit sync` 恢复。

## 5. 原始对话采集管道（Transcript Capture Pipeline）

后台服务按 `raw.scanMinutes` 定时触发采集（`tacit raw scan` 可即时触发，`--force` 单次跳过静默窗口）：

1. **格式注册表分发（`ITranscriptFormat`）**：内置 `claude`、`omp`、`antigravity`（别名 `agy`）三种格式实现，按格式规则发现主会话文件并排除子代理目录（如 Claude `subagents/`、OMP 同名子目录、无 `role == "user"` 的会话）。
2. **提取、噪音清洗与双哨兵**：仅提取 `user` / `assistant` 文本、单行 `tool` 意图摘要（优先客户端原生 `intent` / `description` / `toolSummary` + 短路径）与可选首行 `meta`（标题与 `~` 缩短的 `cwd`）；清洗 `user` 侧系统注入标签并丢弃 thinking、工具输出与图片；对损坏行、孤立代理字符或无法识别事件按行跳过并记 warning（带消息结构与零提取双哨兵防止格式漂移静默丢数据）。
3. **质量过滤与静默窗口**：按文件 `mtime` 过滤处于 `raw.idleMinutes`（默认 5 分钟）活跃窗口内的写入中会话；丢弃无助手回复残局与极短无工具单轮探活。
4. **先脱敏后截断**：对 PEM 私钥、Authorization 头、URL 账密、JWT、常见 API Key 前缀及敏感键值替换为 `[REDACTED]`，之后再将工具摘要与标题截断至 `160` 字符。
5. **双时间口径与幂等水位线**：归档路径 `<YYYY-MM>` 锚定首条已提取消息时间并持久化在 `state/transcripts.json`（跨月续聊原位更新），同时以 SHA-256 哈希去重保证幂等；列表排序、活跃月过滤与首页按天归属统一按文件最后一条真实记录的时间戳，经 `TranscriptFiles` O(1) 头尾读取完成。

## 6. 上下文托管区块注入（Managed Block Injection）

服务按 `config.yaml` 中每个客户端（`name` + `contextFile`，禁止多个客户端共用同一文件）独立渲染 `<!-- tacit:begin ... -->` 至 `<!-- tacit:end -->` 区块：

- 区块外手写内容字节级保留，仅当渲染输出变化时写盘，目标文件不存在时自动创建。
- 渲染内容统一使用英文结构词，依次包含：本机标识、经当前机器名与客户端名 `{expr}` 过滤并剥离前缀后的 Persona 四节、过滤后非空的 `Domain` 触发器列表（命令提示为 `tacit persona <domain> --client <name>`）、所有 `active` 主线单行索引，以及精炼读写引导（引导按需调用 `tacit page search`、`tacit page list`、`tacit raw search`、`tacit ws show`，不在托管区块输出本地路径，写前由 `tacit guide` 提供本机 `memory/` 根目录实际路径与格式规范）。
- `raw/` 永不注入托管区块。

## 7. 安全模型与网络边界（Security Model）

TacitMemory 面向单用户本机或受信任私网（局域网 / Tailscale），不设登录密码鉴权：

- **直连私网白名单**：监听 `0.0.0.0:<port>`，严格基于直连套接字对端 IP 放行回环、`10/8`、`172.16/12`、`192.168/16`、`100.64/10`、`fc00::/7`、`fe80::/10`，其余一律返回 `403 ApiSourceRefused`。不读取 `X-Forwarded-For`，禁止置于反向代理或公网负载均衡之后。
- **CSRF、DNS 重绑定与路径边界**：所有 `/api/*` 与 `/ui/*` 请求校验 `Origin` 同源与 `Host`（回环地址、直连 IP、本机名含 `.local` / `.ts.net` 或 `server.allowedHosts`）；所有 `POST` / `PUT` 强制 `Content-Type: application/json`；所有 slug 与相对路径读取拒绝目录穿越。
- **密钥与配置隔离**：`GET /api/settings` 永不回显 `apiKey` 明文（附 `Cache-Control: no-store`），环境变量密钥不可经网页修改；模型未配置时允许启动以便前往设置页填写，期间检索端点返回 `503 ModelsNotConfigured`，主线写入与只读接口不受影响。
- **Web 界面边界**：托管于 `/ui`（仅响应 `GET`/`HEAD`），定位为只读白盒浏览器与轻量控制台——仅提供主线切状态、设置保存与进程内重启；顶栏搜索在细节页（`/api/pages/search`）与原始对话（`/api/raw/search`）之间切换。
