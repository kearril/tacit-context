# v1 迁移到 v2 操作手册

本手册用于指导 Agent 或用户将 v1 上下文仓（旧称记忆库）一次性迁至 v2 格式。迁移由人工/Agent 按文件手工改写（不提供自动转换脚本），通过 v2 离线命令 `tacit check --context <路径>` 验收。

## 0. 开始前

1. 确认上下文仓路径与迁移分支名（建议 `v2-migration`）；不改原分支、不碰运行中的 v1 服务与配置，除非用户要求否则不推送。
2. 确认工作区干净后执行 `git switch -c <迁移分支>`。
3. 准备 v2 版 `tacit`（发行包或源码构建），先跑一次 `tacit check --context <上下文仓路径>` 保存初始问题清单（迁移期间不启动 v2 `tacit serve`）。

## 1. 逐类改写规则

结构词一律英文；正文保留原语言与全部信息，不翻译、不缩写。拿不准归属的条目放最接近位置并在交付报告列出。

### `persona.md`
| v1 结构 | v2 去向 |
| :--- | :--- |
| `## Red lines` | `## Must` |
| `## Working rules`、`## Preferences` | `## Defaults` |
| `## Profile`（关于人） | `## About me` |
| `## Profile`（机器、工具、环境） | `## Capabilities` |
| `## Domain: <slug>` | 保留，内部三级标题按上表改名 |
| `## Workstream: <name>` | 移入 `workstreams/<name>.md` 的 `## Conventions`，从 `persona.md` 删除 |

- 单机或单端生效条目在 `- ` 后加 `{expr}` 前缀（如 `{workstation}`、`{claude|omp}`、`{workstation,claude}`，标签限定 `[a-z0-9-]`）。
- 删除条目前的来源注释（`<!-- ... quote「…」 -->`）。

### `candidates.md`
- v2 不再使用 `candidates.md` 候选审批流：仍有效的规则直接并入 `persona.md`（`Scope: workstream:<name>` 并入对应主线 `## Conventions` 并在报告中列出），其余与拒绝列表直接丢弃并删除 `candidates.md`（若旧仓残留，新版 `tacit check` 亦静默忽略）。

### `workstreams/<slug>.md`
将 `workstreams.md` 条目、`recent/*.md` 中 `[<name>]` 活动、原 `pages/<name>/` 下 `type: work` 页及 `persona.md` 中该主线约定汇总为一页（文件名中 `.` / `_` 改 `-`，同步更新引用）：

```markdown
---
status: active   # active | paused | done
summary: 一句话概述（可选）
---

## Background
<背景与关键位置>

## Conventions
- <主线约定>

## State
<当前进度、下一步与未决项>

## Log
- 2026-10-31 (dev-box): <近期活动，一行一条，最多 4 条，新的在后>
```

- `## Log` 机器名取自原 `on <机器名>`（缺失则省略括号），超出 4 条的旧活动留存在 Git 历史，仍有价值的结论并入 `State` 或页面；无归属活动中有长期价值的转为页面，其余丢弃并在报告中统计数量。

### `pages/<slug>.md` 与删除项
| v1 字段 / 路径 | v2 改法 |
| :--- | :--- |
| `pages/<ws>/<slug>.md`、`_topics/<slug>.md` | 全部平铺至 `pages/<slug>.md`（重名加主线前缀并同步改引用） |
| `title` | 保留为必填单行标题 |
| `summary` | 新增必填单行摘要（概括核心结论或适用范围） |
| `updated` | 取原 `dates.last`（缺失取 `git log -1 --format=%cs -- <文件>`），格式 `YYYY-MM-DD` |
| `related: [a/b, c/d]` | 删除，正文内嵌 `[[b]]`、`[[d]]`（无合适段落时文末加 `Related: [[b]], [[d]]`） |
| `type` / `tags` / `aliases` / `dates` / `verified` / `supersedes` / `deprecated` | 全部删除；已过时或被推翻的旧页直接删除文件（或将仍有价值的结论并入现行页，历史留存在 Git） |
| `## Sources` | 可选普通正文，不再作为特殊结构节 |

改写完成后删除 `recent/`、`workstreams.md` 及已空的子目录（`.cache/` 未入 Git，可留可删），确保每篇 Page 正文非空且不含指向已删页的 `[[slug]]` 死链。

## 2. 验收与交付

1. 运行 `tacit check --context <上下文仓路径>` 直到输出 `no problems`（退出码 `0`），禁止为过检删除有效内容。
2. 按类型分次提交（`migrate: persona`、`migrate: workstreams`、`migrate: pages`、`migrate: remove v1 files`）。
3. 交付 `git diff <原分支>...<迁移分支>` 与简洁迁移报告（各类文件数量变化、重命名与消歧项、归属存疑项、丢弃项统计），由用户决定合并与各设备切换时机。

## 3. 配置与环境切换收尾

- **重写 `config.yaml` 与目录迁移**：切换至 v2 后将本地仓目录从 `~/.tacit/memory` 移至 `~/.tacit/context`（或显式配置 `context.path`），在网页设置页重填或手改配置，将 v1 的 `memory.path` 改为 `context.path` 并删除 v1 未知键（`server.host`、嵌入模型 `provider`、`models.reranker`、`language`、`backup`）。
- **初始化 `raw/` 仓**：在各设备运行 `tacit init`（按需加 `--raw-remote <地址>`）补建 `raw/` 仓库，已有 `context/` 不受影响。
- **清理客户端旧接线**：移除客户端配置中的 v1 HTTP MCP（`/mcp`）与旧 `tacit-memory` / `tacit-remember` / `tacit-consolidate` Skill 链接；原有 `<!-- tacit:begin ... -->` 托管区块会在 v2 服务启动后自动原位更新。
- **清理旧目录残留（可选）**：确认 v2 稳定后可删除 `~/.tacit/` 下 v1 遗留的 `backups/`、`prompts/`、`bindings.json`、`access.json` 与 `.cache/`。
