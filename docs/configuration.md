# TacitContext 配置参考

配置变更均在重启后生效（网页设置页「重启」支持进程内按磁盘配置重载，失败时回退原配置）。`config.yaml` 仅落盘非默认项、不保留注释，加载时严格拒绝任意未知键与多文档 YAML。

## 1. 环境变量

所有环境变量在进程启动时读取，非空时优先于 `config.yaml`。

| 环境变量 | 作用 |
| :--- | :--- |
| `TACIT_HOME` | 覆盖配置与数据根目录（默认 `~/.tacit`） |
| `TACIT_EMBEDDING_API_KEY`、`TACIT_DECISION_API_KEY` | 覆盖对应模型的 `apiKey`（网页设置页不可修改环境变量密钥） |

## 2. `config.yaml` 参数表

```yaml
server:
  port: 18888
  allowedHosts: [dev-box.example.internal]
machine:
  name: dev-box
  description: Primary workstation
context:
  path: ~/.tacit/context
raw:
  path: ~/.tacit/raw
  scanMinutes: 15
  idleMinutes: 5
sync:
  pullMinutes: 5
clients:
  - name: claude
    contextFile: ~/.claude/CLAUDE.md
    sessionsDir: ~/.claude/projects
    capture: [python3, ~/.tacit/plugins/claude.py]
models:
  embedding:
    url: https://...
    model: ...
  decision:
    provider: cloudflare   # 可选，省略时走 System One 协议
    url: https://...
    model: ...
retrieval:
  topK: 5
  abstainThreshold: 0.85
```

所有节均可省略并采用默认值；仓库远端唯一来源为各自 Git 仓的 `origin`，`config.yaml` 不设 `remote` 键。

| 配置键 | 默认值 | 网页可改 | 校验与约束 |
| :--- | :--- | :---: | :--- |
| `server.port` | `18888` | 否 | `1–65535`；监听 `0.0.0.0` 但仅服务私网（见 [`design.md`](design.md) 第 7 节），无法监听全地址时退回 `127.0.0.1` |
| `server.allowedHosts` | `[]` | 是 | 额外允许的纯 DNS 主机名（无协议/端口/通配符）；本机名、`.local`、`.ts.net` 与直连 IP 已自动放行 |
| `machine.name` | 系统主机名规整 | 否 | `1–32` 位 `[a-z0-9-]`；用于 `{expr}` 过滤、主线日志前缀与 `raw/<machine>/` |
| `machine.description` | 空 | 是 | 单行说明（无换行），显示在托管区块 `Machine:` 行 |
| `context.path` | `TACIT_HOME/context` | 否 | 支持 `~` 展开 |
| `raw.path` | `TACIT_HOME/raw` | 否 | 支持 `~` 展开 |
| `raw.scanMinutes` | `15` | 是 | `0–1440`；`0` 关闭后台定时采集 |
| `raw.idleMinutes` | `5` | 是 | `1–1440`；文件距最后修改不足此分钟数时留待下次扫描 |
| `sync.pullMinutes` | `5` | 是 | `0–1440`；双仓共用定时拉取周期，`0` 关闭定时拉取 |
| `clients[].name` | —（必填） | 是 | `1–32` 位 `[a-z0-9-]`，配置内唯一 |
| `clients[].contextFile` | —（必填） | 是 | 全局上下文文件路径，**多个客户端不得指向同一文件** |
| `clients[].sessionsDir` | 空 | 是 | 传给采集插件的原始会话目录（支持 `~` 展开）；完全可选，省略时向插件传 `null` |
| `clients[].capture` | 空 | 是 | 外部采集插件启动命令参数数组（如 `[python3, ~/.tacit/plugins/claude.py]`），不经 Shell 拼接；仅展开等于 `~` 或以 `~/`、`~\` 开头的参数；非空数组且每项不可为空白；省略时仅注入托管区块、不采集（协议见 [`capture-plugins.md`](capture-plugins.md)；旧键 `clients[].format` 已退役并拒绝加载） |
| `models.embedding` | 空 | 是 | OpenAI Embeddings 协议（不允许 `provider`）；配置时 `url`（完整地址，不拼路径）与 `model` 均必填，`apiKey` 可选 |
| `models.decision` | 空 | 是 | System One 协议或 `provider: cloudflare`；配置时 `url` 与 `model` 均必填，`apiKey` 可选 |
| `retrieval.topK` | `5` | 是 | `1–16`；单次检索最大返回条数 |
| `retrieval.abstainThreshold` | `0.85` | 是 | `0–1`；决策模型整体弃答阈值 `P(none)` |

> 内置常量（不可配置）：每侧召回 `30`、单层候选池上限 `16`、单条最低概率 `0.01`。

## 3. 模型接入与网页设置接口

- **模型留空行为**：未配置任一模型时服务仍可启动以便前往设置页填写，期间完整检索端点统一返回 `503 ModelsNotConfigured`，但 `tacit raw search --fast`（纯 FTS5 词法快搜）、主线写入与只读查询均可正常工作；已配置但运行时临时不可用时，检索按 [`design.md`](design.md) 第 2 节降级。
- **密钥与直测**：`GET /api/settings` 永不返回明文 `apiKey`（仅返回来源）；`POST /api/probe` 支持携带表单参数直测连通性而不写盘（CLI `tacit probe` 测试已保存配置）。
- **乐观锁与客户端预设**：`PUT /api/settings` 仅提交变更项并携带读取时的 `hash`（文件并发修改返回 `409`，含只读项整体拒收）；接口内置常见客户端预设，选用后可自由修改路径。
- **常见模型参考**：嵌入模型如 `BGE-M3`（`@cf/baai/bge-m3`）、`Qwen3-Embedding`（`0.6B` / `4B`）；决策模型如 TypeSafe `jev-latest`、Cloudflare `clef` / `clef-flash`（`@cf/cloudflare/clef`）。默认 `abstainThreshold = 0.85` 基于 `jev-latest` 标定，换用其他决策模型时可参考 [`benchmarks.md`](benchmarks.md) 核对或直接使用默认值。
