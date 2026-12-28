# 原始对话采集插件协议（Capture Plugin Protocol v1.1）

TacitContext 不在核心二进制中内置客户端日志解析器，而是通过极薄的「源级单次调用 `stdin`/`stdout` 协议」把发现、过滤、噪音清洗与采集粒度交给外部插件；宿主专注安全底线（合法性校验、强制脱敏、归档路径、Git 提交、水位线持久化与索引更新）。

**协议完全语言无关**：只要遵循本文档的 `stdin` JSON 输入、`stdout` NDJSON 输出与退出码契约，插件可用任意语言实现（独立编译的二进制、Python、Node/Bun、Go、Rust、Shell 等均可）。仓库 `plugins/capture/` 随附三份零第三方依赖的纯标准库 Python 3 **参考实现**（`claude.py`、`omp.py`、`antigravity.py`）；本机使用时建议复制到自定义目录（例如 `~/.tacit/plugins/`）并在 `config.yaml` 中指向该路径，便于按需定制且不被包管理器升级覆盖。

## 1. 在 `config.yaml` 中配置插件

在对应客户端下设置 `capture`（字符串数组，直接按参数列表启动，**不经过 Shell 拼接**）：

```yaml
clients:
  - name: claude
    contextFile: ~/.claude/CLAUDE.md
    capture: [python3, ~/.tacit/plugins/claude.py]
  - name: custom-binary
    contextFile: ~/.custom/AGENTS.md
    # 插件完全自主决定数据源（单目录、多目录、SQLite 或自定义接口），支持任意语言编译的二进制或解释器
    capture: [~/.tacit/plugins/custom-capture]
  - name: custom-ts
    contextFile: ~/.other/AGENTS.md
    capture: [bun, run, ~/.tacit/plugins/custom.ts]
```

- **路径展开规则**：宿主仅对 `capture` 数组中等于 `~` 或以 `~/`、`~\` 开头的参数展开家目录；命令名与选项（如 `python3`、`bun`、`run`）原样保留。
- **跨平台编码与超时**：宿主启动子进程时默认注入 `PYTHONUTF8=1`（若环境未设置，仅用于确保 Python 插件在各平台默认按 UTF-8 读写，不影响其他语言插件）；单次调用超时 `60s`，超时或取消时终止整棵子进程树。
- **离线校验**：`tacit check` 仅校验 `capture` 语法（非空数组、无空白项），不检查外部命令在磁盘或 `PATH` 上是否存在。

## 2. 宿主 → 插件（`stdin`）

每次扫描对每个配了 `capture` 的客户端**仅启动 1 次子进程**，通过 `stdin` 写入单个 UTF-8 无 BOM JSON 对象后立即关闭输入流（EOF）：

```json
{
  "version": "1.1",
  "client": "claude",
  "machine": "dev-box",
  "idleMinutes": 5,
  "force": false,
  "known": {
    "my-app/sess-1.jsonl": "1731400000000000000:4821"
  }
}
```

| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `version` | `string` | 协议版本，固定为 `"1.1"` |
| `client` | `string` | `config.yaml` 中的客户端名 |
| `machine` | `string` | 本机 `machine.name` |
| `idleMinutes` | `integer` | `raw.idleMinutes` 静默等待窗口（分钟） |
| `force` | `boolean` | 为 `true` 时忽略静默窗口，立即采集活跃会话 |
| `known` | `object` | 本客户端已记录的 `{ "<key>": "<cursor>" }` 映射；执行 `--rescan` 时为空对象 `{}` |

## 3. 插件 → 宿主（`stdout` NDJSON）

插件在 `stdout` 逐行输出 UTF-8 JSON 事件（调试信息与报错输出到 `stderr`，宿主会记录到服务日志）：

### `session`：输出一场规范化会话

```json
{
  "type": "session",
  "key": "my-app/sess-1.jsonl",
  "id": "sess-1",
  "cursor": "1731400000000000000:4821",
  "meta": {
    "title": "Fix sqlite lock",
    "cwd": "/home/user/projects/my-app"
  },
  "entries": [
    {"ts": "2026-11-12T10:00:00Z", "role": "user", "text": "Why does sqlite lock?"},
    {"ts": "2026-11-12T10:00:02Z", "role": "tool", "summary": "Edit: Disable pooling (src/db.cs)"},
    {"ts": "2026-11-12T10:00:05Z", "role": "assistant", "text": "Set Pooling=False and WAL busy_timeout."}
  ]
}
```

- `key`（必填非空）：该客户端内稳定唯一键，用于增量跳过与跨月续聊原位更新。
- `id`（必填）：归档短文件名，须匹配 `^[A-Za-z0-9_][A-Za-z0-9._-]*$`（非法值会被宿主拒绝跳过）。
- `cursor`（必填字符串）：变动记号（如 `mtime_ns:size` 或数据库版本号），未变化时插件应直接跳过不输出任何事件。
- `meta`（可选）：可含 `title` 与 `cwd`。
- `entries`（必填数组）：仅接受 `role = "user"` / `"assistant"`（需非空白 `text`）与可选 `role = "tool"`（需非空白 `summary`）；至少须含 **1 条 `user` 或 `assistant`**，否则宿主按跳过处理。

### `skip`：标记已过滤会话

```json
{"type": "skip", "key": "my-app/tiny.jsonl", "cursor": "1731400000000000000:120"}
```

用于记录被插件主动过滤的会话（子代理、极短探活等），使后续扫描可直接根据 `known[key] == cursor` 跳过，避免反复解析。若该 `key` 此前已有归档文件，宿主仅更新 `cursor` 而**保留已有归档与路径**。

### `waiting`：汇总静默窗口内的活跃会话数

```json
{"type": "waiting", "count": 2}
```

## 4. 宿主安全底线与原子提交

- **单端原子容错**：仅当插件以退出码 `0` 结束时才提交该客户端的归档与水位线；启动失败、超时或非零退出时丢弃该客户端本次全部部分输出，并在 `raw scan` 结果的 `clients[].error` 记录退出码与 `stderr` 尾部摘要，不影响其他客户端。
- **强制脱敏与规整**：宿主将 `meta.title`、`meta.cwd`、`entry.text`、`entry.summary`、插件 `stderr` 与本轮错误详情中的凭据统一经内置 Gitleaks 规则与随程序集内嵌的补充规则（`secret-rules.toml`）检测，命中值替换为 `[REDACTED]`；本轮采集的全部待落盘字段合并为单次批量扫描，无法按字面量定位的解码命中整行替换；脱敏引擎失败时该客户端本轮不落盘、不推进水位线并记录错误。`cwd` 自动将家目录缩为 `~`；`title` 与 `tool.summary` 规整为单行并在脱敏后截断至 `160` 字符；所有时间戳归一化为定宽 UTC ISO-8601（`yyyy-MM-dd'T'HH:mm:ss.fff'Z'`）。
- **幂等与碰撞检测**：首次按首条 `entry.ts` 前 7 位定月写入 `raw/<machine>/<client>/<YYYY-MM>/<id>.jsonl`，已有非空 `output` 时原位更新；重名碰撞仅按 `state/capture.db` 中同 `client` 其他 `key` 是否占用同一 `output` 判定，确有碰撞时追加 `-<8位hash>`；落盘前做 SHA-256 比对，未变化则不写盘；先提交本机 Git 再批量提交 `state/capture.db`。

## 5. 官方参考插件默认粒度与调试方法

`plugins/capture/{claude,omp,antigravity}.py` 默认采用统一推荐粒度：**`meta(title, cwd)` + `user` + `assistant` + 仅行动类 `tool`（执行命令/脚本与写/改文件）**，丢弃只读探测工具、`thinking`、工具原始输出、图片、框架噪音标签、占位文本、子代理会话与极短无工具单轮探活。

行动类 `tool` 摘要按工具入参格式分层生成：入参包含非空命令字段（`commandline` / `command` / `cmd`）时优先输出 `<tool>: <单行规整命令>`，将截断预算留给具体命令与参数以支撑精确词法召回；不含命令字段的文件编辑类工具输出 `<tool>: <意图/描述> (<parent>/<file>)`（缺描述时回退路径或单行参数）；脚本执行类工具（如 omp `eval`）输出 `<tool>: <意图>`，缺意图时依次回退参数标题与代码首行。

三份参考插件面向各客户端的 CLI 版本（Claude Code、omp、Antigravity CLI），各自内置对应客户端的标准会话目录（`~/.claude/projects`、`~/.omp/agent/sessions`、`~/.gemini/antigravity-cli/brain`），并提供可选命令行参数 `--sessions-dir <路径>`（脚本内支持 `~` 展开）用于自定义目录或测试隔离；该参数属于参考脚本自身用法，而非协议约定。Desktop 版或其他客户端需按本协议自行编写或适配。目标目录不存在时静默以退出码 `0` 结束，传入未知选项时向 `stderr` 报错并以非零退出码结束。

### 本地独立调试插件

无需启动 `tacit serve`，直接向脚本喂一段 JSON 即可查看原始 NDJSON 输出与 `stderr`：

```bash
printf '{"version":"1.1","client":"claude","machine":"dev-box","idleMinutes":5,"force":true,"known":{}}\n' \
  | python3 plugins/capture/claude.py --sessions-dir /path/to/sessions
```

### 通过服务演练与重扫

```bash
tacit raw scan --client claude --dry-run --rescan   # 演练单端全量解析，不写盘、不改水位线
tacit raw scan --client claude --force              # 立即采集活跃会话
tacit raw scan --client claude --rescan             # 重解析现存源会话并原位更新（不删旧归档）
```
