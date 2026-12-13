# TacitContext 文件格式规范

持久化数据分属两个独立私有 Git 仓库：长期提炼上下文（`context/`，Markdown）与原始对话归档（`raw/`，JSONL）。服务写出的全部仓库文件均采用 **UTF-8 无 BOM + LF 换行**；`tacit init` 写入 `.gitattributes`（`* text=auto eol=lf`）。

## 1. 目录布局与命名

```text
context/
├── .gitattributes
├── persona.md                  # 行为规则与按需加载的领域规则
├── workstreams/<slug>.md       # 持续推进的主线
└── pages/<slug>.md             # 扁平存放的常青手册与细节页

raw/
├── .gitattributes
└── <machine>/<client>/<YYYY-MM>/<session>.jsonl
```

文件名 `<slug>` 限定 `[a-z0-9-]` 且首尾非连字符；可用 `tacit check [--context <路径>]` 离线校验全部格式、双目录 `[[slug]]` 死链与高置信度秘钥。

## 2. `persona.md`

由四个固定顶层节（`Must`、`Defaults`、`About me`、`Capabilities`）与任意 `## Domain: <slug>` 块组成（块内三级小节同样使用这四个名称），支持多行规则，不设字数与条数上限：

```markdown
# Persona

## Must
- Always verify before acting.
- {workstation} Use pwsh instead of legacy Windows PowerShell.

## Defaults
- {workstation,claude|omp} Keep terminal command outputs concise.

## About me
- Maintains a home server and a desktop workstation.

## Capabilities
- Local tools installed: rg, fd, jq, duckdb.

## Domain: network-proxy
Trigger: When editing proxy rules or debugging routing latency.

### Must
- {dev-box} Never expose loopback-only proxies to public interfaces.
```

- **Domain 声明**：`## Domain: <slug>` 后紧跟 `Trigger: <单行触发条件>`；按当前环境过滤后无有效规则的 Domain 不会注入托管区块。
- **适用标签前缀 `{expr}`**：仅识别紧贴列表项开头的 `^{<expr>}\s+`（不误判代码块或 JSON）：
  - 标签名限定 `[a-z0-9-]+`，可混写机器名与客户端名；
  - `,` 为 **AND**、`|` 为 **OR**，**`|` 优先级高于 `,`**（如 `{workstation,claude|omp}` = `workstation AND (claude OR omp)`）；
  - 省略表示全局生效；渲染托管区块或 `tacit persona <domain> --client <client>` 时自动剥离 `{...}` 前缀。
- **直接编辑与校验**：不提供 CLI 写入子命令；用户或 Agent 经确认后直接编辑 `persona.md`（可经 `tacit guide` 获取本机 `context/` 根目录实际绝对路径），编辑后运行 `tacit check` 校验格式与秘钥，运行中的服务会在静默 5 秒后自动刷新各客户端托管区块、提交为 `manual: persona.md` 并推送。

## 3. `workstreams/<slug>.md`

```markdown
---
status: active
summary: Migrate the batch pipeline from cron to a lightweight DAG runner.
---

## Background
Replaced host crontab scripts with a local DAG runner for backfill support; see [[dag-orchestrator-migration]].

## Conventions
- Keep backfill tasks idempotent by partition date.

## State
Core scheduler deployed; monitoring dead-letter retries.

## Log
- 2026-10-19 (dev-box): Finished partition backfill validation.
```

- **页头键**：仅允许 `status`（`active | paused | done`，必填）与单行 `summary`（可选；省略时依次回退取 `## State`、`## Now`、首个非空小节首句）。
- **宽容解析与 `## Log`**：`tacit ws new` 默认生成四节模板，解析时不校验节名，允许省略空节与新增自定义 `## <Section>`（低频精修或自定义小节可直接编辑文件并运行 `tacit check`）；经 `tacit ws update --log` 追加时自动补齐 `YYYY-MM-DD (<machine>): ` 前缀并截断保留最近 **4 条**（更早记录留存在 Git 历史）。
- **关联 Page 摘要联动**：正文代码块与行内代码之外的 `[[slug]]`（支持 `[[slug|alias]]`）会在 `tacit ws show <name>` 末尾按首次出现顺序去重展开存在页面的相对路径、标题与摘要（JSON 附 `referencedPages`），`tacit check` 同步校验死链。

## 4. `pages/<slug>.md`

```markdown
---
title: Shared session cache uses Valkey
summary: Single-node Valkey 8 with key-level TTL jitter and singleflight fill replaces single-process IMemoryCache.
updated: 2026-10-18
---

## Context
Running two replicas exposed cache inconsistency described in [[cache-stampede-incident]].

## Decision
Use Valkey with key-level TTL jitter and singleflight fill.
```

| 页头键 | 约束与语义 |
| :--- | :--- |
| `title` | 必填单行（禁换行），页面标题；同时参与检索上下文前缀 |
| `summary` | 必填单行（禁换行），一句话核心结论或范围；同时参与检索上下文前缀、`page list` 与 `ws show` 展示 |
| `updated` | 推荐，`YYYY-MM-DD`（缺失时宽容解析、`page list` 沉底显示 `-`，`tacit check` 报错；格式非法时解析报错） |

- **正文与生命周期**：正文须非空（仅含页头无正文由 `tacit check` 报错）；采用常青手册模式，过时页面直接就地修改（刷新 `updated`）或删除文件，历史记录由 Git 与 `raw/` 承担。
- **直接编辑与内链**：不提供 CLI 写入子命令，用户或 Agent 直接增删改 `pages/<slug>.md` 后运行 `tacit check`，后台文件监听静默 5 秒后自动增量刷新索引、补向量、提交并推送；正文代码块与行内代码之外的 `[[slug]]` 供检索卡片 `Links:` 提示与 `tacit check` 死链校验。

## 5. `raw/<machine>/<client>/<YYYY-MM>/<session>.jsonl`

每行一个 JSON 对象（LF、无 BOM），不含 thinking、工具输出与图片：

```json
{"ts":"2026-10-30T09:00:00.000Z","role":"meta","title":"Fix build failure","cwd":"~/projects/my-app"}
{"ts":"2026-10-30T09:00:00.000Z","role":"user","text":"Why does the build fail?"}
{"ts":"2026-10-30T09:00:02.000Z","role":"tool","summary":"bash: Run unit tests (Makefile)"}
{"ts":"2026-10-30T09:00:05.000Z","role":"assistant","text":"The fixture hash was outdated."}
```

- **可选首行 `meta`**：存在原生标题或工作目录时写入（`ts` 取首条对话时间，`title` 与 `~` 缩短后的 `cwd` 均经脱敏与单行规整）；缺失时索引与展示层回退至首句 `user` 发言截断。
- **角色与摘要**：宿主仅接受 `user` / `assistant`（含 `text`）与可选 `tool`（含单行 `summary`，脱敏后截断至 `160` 字符），且每场有效会话至少包含 1 条对话消息；所有时间戳统一归一化为定宽 UTC ISO-8601（`yyyy-MM-dd'T'HH:mm:ss.fff'Z'`）。具体采集粒度由外部插件决定（官方参考插件默认仅留行动类工具，见 [`capture-plugins.md`](capture-plugins.md)）。
- **双时间口径**：目录 `<YYYY-MM>` 按首条已提取消息定月（跨月续聊原位更新）；`raw_sessions` 元数据表、`raw list` 排序、活跃月过滤与首页归天按最后一条非 `meta` 记录的 `ts`。
- **脱敏边界**：落盘前由宿主强制替换 PEM 私钥、Authorization 头、URL 账密、JWT、常见 API Key 前缀及敏感键值赋值为 `[REDACTED]`；不对通用长 Base64 字符串做正则替换，避免误伤 commit hash 与路径。
- **片段引用格式**：`raw:<machine>/<client>/<YYYY-MM>/<session>#L<from>-<to>`（可直接传给 `tacit raw show`，默认渲染为干净可读对话并折叠连续工具）。
