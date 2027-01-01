# TacitContext 配置与运维指南

涵盖数据布局、文件格式速查、环境变量与 `config.yaml` 参数表、多机 Git 同步、后台常驻、采集与索引维护、排障速查及升级打包。系统设计原理见 [`design.md`](design.md)，采集插件协议见 [`capture-plugins.md`](capture-plugins.md)，CLI 参数以 `tacit --help` 为准，内置离线文档以 `tacit docs how-to-use` / `tacit docs how-to-search` / `tacit docs how-to-write` 为准。

## 1. 数据布局与文件格式速查

`TACIT_HOME` 默认 `~/.tacit`：

```text
~/.tacit/
├── config.yaml                 # 配置文件（修改后运行 `tacit restart` 原地重载；改 `server.port` 需重启进程）
├── logs/                       # 按天滚动服务日志（tacit-YYYYMMDD.log，保留 14 天）
├── state/                      # 本机运行状态（不进 Git）
│   ├── capture.db              # 本机采集水位线与客户端运行状态 SQLite（与 cache/ 隔离）
│   └── sync-*-paused.txt       # 同步冲突暂停标记
├── cache/                      # 专职服务 raw/ 的派生检索缓存（两库独立校验自愈）
│   ├── index.db                # FTS5、回合与会话元数据索引（可独立删库重建，保留向量）
│   └── vectors.db              # 内容寻址嵌入向量与模型元数据缓存（WAL 挂载）
├── context/                    # 独立私有 Git 仓：长期提炼上下文（Markdown）
│   ├── persona.md
│   ├── workstreams/<slug>.md
│   └── pages/<slug>.md
└── raw/                        # 独立私有 Git 仓：原始对话归档（JSONL）
    └── <machine>/<client>/<YYYY-MM>/<session>.jsonl
```

所有仓库文件统一 **UTF-8 无 BOM + LF 换行**（`tacit init` 自动写入 `.gitattributes`），`<slug>` 限定 `[a-z0-9-]` 且首尾非连字符。随时可跑离线校验 `tacit check [--context <路径>] [--json]` 检查格式、双目录 `[[slug]]` 死链、无效 `{expr}` 适用标签与错位/非 UTF-8 文件。

| 文件 | 格式要点 |
| :--- | :--- |
| `persona.md` | 四个顶层节（`Must`、`Defaults`、`About me`、`Capabilities`）+ 任意 `## Domain: <slug>`（紧跟 `Trigger: <单行条件>` 与同名三级小节）。列表项行首支持 `{expr}` 适用标签（可混写机器名与客户端名，`,` 为 AND、`|` 为 OR 且 `|` 优先，渲染时自动剥离）。无 CLI 写命令，原生文件编辑后静默 5 秒自动热刷新托管区块并提交。 |
| `workstreams/<slug>.md` | 页头仅允许 `status`（`active \| paused \| done`，必填）与单行 `summary`（可选）。正文宽容解析（默认四节 `Background`/`Conventions`/`State`/`Log`，允许省略或自定义小节）；原生文件编辑后 `FileSystemWatcher` 静默 5 秒自动热刷新托管区块并提交（Web 控制台可经 `PUT /api/workstreams/{name}/status` 直接切换或修复异常 `status`）。`Log` 约定末尾追加 `- YYYY-MM-DD (<machine>): ...` 并维护最近 **4 条**；正文代码块外 `[[slug]]` 在 `tacit ws show` 末尾自动展开引用页摘要（`<slug>: <Title> — <Summary>`），已全部解析的纯 wikilink `## References` 小节自动折叠。 |
| `pages/<slug>.md` | 扁平常青手册，页头三键：`title`（必填单行）、`summary`（必填单行）、`updated`（`YYYY-MM-DD`，必填），正文须非空。过时页面直接就地修改或删除；原生编辑后跑 `tacit check`，文件监听静默 5 秒自动提交并推送，不触碰托管区块和检索索引。`tacit page list [--ws <name>\|--all]` 默认按主线折叠汇总页数与主线 `summary` 并展开 `Standalone` 独立页（`--ws <name>` 展开单主线直接关联页，`--all` 扁平去重输出全部 `<slug>`、日期、标题、完整 `summary` 与行尾 `[ws]` 标签）；`tacit page show <slug>` 附头部元信息及 `Links` / `Referenced by` 双向导航。 |
| `raw/.../<session>.jsonl` | 每行一个 JSON 对象，含可选首行 `meta`（`title`、`cwd`）与 `user` / `assistant`（`text`）、`tool`（`summary`，宿主截断至 160 字），至少 1 条对话；时间统一为定宽 UTC ISO-8601。目录 `<YYYY-MM>` 按首条消息定月，列表排序与归天按末条非 `meta` 记录时间，`--since`/`--until` 按会话区间 `[started, ended]` 与过滤区间相交匹配。宿主落盘前按内置 Gitleaks 规则与随程序集内嵌的补充规则（`secret-rules.toml`）统一脱敏为 `[REDACTED]`，覆盖 PEM 私钥、Authorization、URL 账密、JWT、常见平台 token、Context7 `ctx7sk-` 与赋值型密钥；脱敏失败时该端本轮不落盘且不推进水位线。检索与列表默认展示确定性 8 位 hex 短句柄 `raw:<hash8>#L<from>-<to>`（碰撞时自动延长），同时兼容完整规范路径。 |

## 2. 环境变量与 `config.yaml`

环境变量在进程启动时读取，非空时覆盖 `config.yaml`：

| 环境变量 | 作用 |
| :--- | :--- |
| `TACIT_HOME` | 覆盖配置与数据根目录（默认 `~/.tacit`） |
| `TACIT_EMBEDDING_API_KEY`、`TACIT_DECISION_API_KEY` | 覆盖对应模型的 `apiKey`（网页设置页不可修改环境变量密钥） |

`config.yaml` 仅落盘非默认项、不保留注释，加载时严格拒绝未知键与多文档 YAML；修改后运行 `tacit restart` 或在网页设置页点击「重启」进程内重载（失败自动回退原配置）。仓库远端唯一来源为各自 Git 仓 `origin`，配置文件不设 `remote` 键。

默认 Web 控制台入口为 `http://127.0.0.1:18888/`（自动跳转到 `/ui/`），设置页为 `http://127.0.0.1:18888/ui/settings`；服务仅接受回环与私网来源访问。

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
    capture: [python3, ~/.tacit/plugins/claude.py]
models:
  embedding:
    url: https://...
    model: ...
    queryPrefix: "query: " # 可选，用于非对称嵌入模型的查询侧；留空则原样编码
  decision:
    provider: cloudflare   # 可选，省略时走 System One 协议
    url: https://...
    model: ...
retrieval:
  topK: 5
  abstainThreshold: 0.85
```

| 配置键 | 默认值 | 网页可改 | 校验与约束 |
| :--- | :--- | :---: | :--- |
| `server.port` | `18888` | 否 | `1–65535`；监听 `0.0.0.0` 但按直连 IP 仅放行私网，监听失败时退回 `127.0.0.1` |
| `server.allowedHosts` | `[]` | 是 | 额外允许的纯 DNS 主机名（无协议/端口/通配符）；本机名、`.local`、`.ts.net` 与直连 IP 已自动放行 |
| `machine.name` | 系统主机名规整 | 否 | `1–32` 位 `[a-z0-9-]`；用于 `{expr}` 过滤、主线日志前缀与 `raw/<machine>/` |
| `machine.description` | 空 | 是 | 单行说明，显示在托管区块 `Machine:` 行 |
| `context.path` / `raw.path` | `TACIT_HOME/{context,raw}` | 否 | 支持 `~` 展开 |
| `raw.scanMinutes` | `15` | 是 | `0–1440`；`0` 关闭后台定时采集 |
| `raw.idleMinutes` | `5` | 是 | `1–1440`；源会话距最后修改不足此分钟数时留待下次扫描 |
| `sync.pullMinutes` | `5` | 是 | `0–1440`；双仓共用定时拉取周期，`0` 关闭定时拉取 |
| `clients[].name` | —（必填） | 是 | `1–32` 位 `[a-z0-9-]`，配置内唯一 |
| `clients[].contextFile` | —（必填） | 是 | 全局上下文文件路径，**多个客户端不得共用同一文件** |
| `clients[].capture` | 空 | 是 | 外部采集插件启动命令参数数组（不经 Shell 拼接，仅展开 `~`、`~/`、`~\` 开头项；非空且不可含空白项；省略时仅注入不采集） |
| `models.embedding` | 空 | 是 | OpenAI Embeddings 协议（禁写 `provider`）；配置时 `url`（完整地址）与 `model` 均必填，`apiKey` 与 `queryPrefix` 可选（`queryPrefix` 仅拼在查询侧、保留前后空格与换行，修改不重算文档向量） |
| `models.decision` | 空 | 是 | System One 协议或 `provider: cloudflare`（禁写 `queryPrefix`）；配置时 `url` 与 `model` 均必填，`apiKey` 可选 |
| `retrieval.topK` | `5` | 是 | `1–16`；单次检索最大返回条数 |
| `retrieval.abstainThreshold` | `0.85` | 是 | `0–1`；决策模型整体弃答阈值 `P(none)`（默认按 `jev-1.14.0` 标定，换用其他模型可参考 [`benchmarks.md`](benchmarks.md)） |

- **模型留空与探测**：模型留空或仅配单侧时服务均可正常启动，`context/` 全量读写浏览与 `tacit raw find` / `outline` / `locate` 均可用；`raw search` 按已配置模型自动降级并在 `notes` 中标明 `not configured` 原因（缺嵌入走纯 FTS5，缺决策跳过门控与弃答并省略概率）。`GET /api/settings` 永不回显明文密钥，`POST /api/probe` 支持在网页保存前直测模型，`PUT /api/settings` 携带 `hash` 乐观锁防并发覆盖。常见嵌入参考 `BGE-M3` / `Qwen3-Embedding`，决策参考 TypeSafe `jev-latest` / Cloudflare `clef`。

## 3. 多机 Git 同步与后台常驻

### 接入双私有远端
1. 准备两个**空**私有 Git 远端（自建 `git init --bare` 或托管平台空仓，勿初始化 README）。
2. 首台机器运行 `tacit init --context-remote <地址> --raw-remote <地址>`（或手动 `git remote add origin`），启动 `tacit serve` 并配好模型后重启（或执行 `tacit sync`）。
3. 其余机器执行相同 `tacit init --context-remote ... --raw-remote ...` 克隆双仓，设置各自的 `machine.name` 与本机客户端。

### 非交互认证与冲突恢复
- **认证**：后台同步强制非交互（SSH 启用 `BatchMode=yes`）。SSH 须提前信任主机指纹并在 `~/.ssh/config` 显式写 `IdentityFile`；HTTPS 须先在终端 `git fetch` 缓存凭据；配完执行 `tacit sync` 验证。
- **冲突恢复**：离线时本地提交照常落盘，待恢复在线后自动同步推送；拉取遇 rebase 冲突或存在 `.git/index.lock` / 未完成 rebase 时生成 `state/sync-<repo>-paused.txt` 并暂停该仓同步，进入对应仓库用原生 `git` 解完冲突或清锁后，运行 `tacit sync` 即可恢复。

### 后台常驻与环境变量
- `tacit serve` 默认前台运行（缺少 `config.yaml` 时拒绝启动并提示先 `tacit init`）；推荐直接用 `tacit service install` 一键注册当前用户级后台常驻服务（均免管理员提权，缺少 `config.yaml` 且服务管理器可用、端口无冲突时自动执行等效初始化，并自动将 Homebrew / Scoop 路径归一为稳定软链/当前目录）：
  - **macOS**：`~/Library/LaunchAgents/io.tacitcontext.service.plist`（`KeepAlive: { SuccessfulExit: false }`，早期错误日志写至 `logs/service-stderr.log`）；
  - **Linux**：`~/.config/systemd/user/tacit.service`（`Restart=on-failure`；无头服务器长期常驻需执行 `loginctl enable-linger $USER`）；
  - **Windows**：当前用户登录触发的计划任务 `\TacitContext\Service`（无运行时间与电池限制，自动隐藏独立控制台窗口）。
- 常用控制命令：`tacit service status`、`tacit service start`、`tacit service stop`、`tacit service restart`（进程级重启，改 `server.port` 或升级二进制后使用）、`tacit service uninstall`；全部支持 `--json`，`install --no-start` 仅写配置不立即启动。
- **系统托盘伴生应用（`tacit-tray`）**：发行包随 `tacit` 并排提供轻量纯托盘可执行文件 `tacit-tray`（Windows 为 `tacit-tray.exe`），可通过 `tacit tray [--no-autostart]` 分离启动，或在桌面机上执行 `tacit service install --tray` **仅**注册托盘登录自启（不安装 OS 后台服务，非图形会话写入自启项后正常返回；`tacit service uninstall` 仍幂等清理 OS 后台服务与托盘自启）：
  - **macOS**：图形会话 LaunchAgent（`~/Library/LaunchAgents/io.tacitcontext.tray.plist`，`KeepAlive: false`、`LimitLoadToSessionType: Aqua`）与本机免公证快捷壳 `~/Applications/TacitContext.app`（支持 Spotlight 搜索启动）；
  - **Linux**：XDG 桌面自启文件 `$XDG_CONFIG_HOME/autostart/tacit-tray.desktop`（默认 `~/.config/autostart/tacit-tray.desktop`，使用 D-Bus StatusNotifierItem 协议，零 GTK 依赖）；
  - **Windows**：当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `TacitContextTray`（Scoop 安装同步创建开始菜单快捷方式；无控制台窗口的 `tacit-tray.exe` 嵌入 `PerMonitorV2` 高 DPI 应用清单并辅以运行时动态 API 兜底，直接以 `CREATE_NO_WINDOW` 拉起 `tacit.exe serve`，不依赖计划任务）。
  - 托盘通过混合附着自动识别 `Service` / `Tray` / `External` / `Stopped` / `Conflict` 五态：启动时先完成首轮本地状态探测再建图标（避免闪灰；Windows 先查内核 TCP 监听表再做 HTTP 校验，绕开未监听回环端口 ~2s 拒绝退避），若未运行则默认自动拉起（缺少 `config.yaml` 时自动执行 `tacit init`）；「开机自启」勾选框仅控制 `tacit-tray` 自身登录自启，不安装/卸载 OS 后台服务、不启停正在运行的后端、也不改变退出语义；启停与重启点击后立即进入过渡态，失败原因追加写入 `logs/tray.log` 并提示。
  - 退出时托盘托管或已停止状态固定显示「退出 TacitContext」并优雅停止托管子进程，仅附着外部手动 `tacit serve` 或遗留独立 OS 服务时显示「退出托盘」且不动对应进程。
  - 托盘菜单随系统语言自动切换中/英（macOS 读 `NSLocale`、Windows 读 `GetUserDefaultUILanguage`、Linux 遵循 `LC_ALL`/`LC_MESSAGES`/`LANG`/`LANGUAGE` 优先级），状态区仅保留单行运行状态/过渡态与版本号（端口、归属模式及冲突详情保留在图标 Hover Tooltip，Windows 截断在 128 UTF-16 字符以内），启停操作合并为单个动态菜单项；每 6 小时低频调用 `GET /api/update-check` 更新菜单与角标，手动点击「检查更新」后通过非阻塞原生提示反馈结果（macOS `NSAlert`、Windows `Shell_NotifyIconW` `NIF_INFO` 右下角通知横幅且支持点击打开下载页、Linux `notify-send`）。
- `install` 会将当前 `PATH` 与非默认 `TACIT_HOME` 写入服务环境，但绝不将 `TACIT_EMBEDDING_API_KEY` / `TACIT_DECISION_API_KEY` 写入明文服务文件；若用环境变量提供模型密钥，请按系统方式单独注入或写入 `config.yaml`。

## 4. 采集、日志与索引维护

- **原始对话采集与清理**：按 `raw.scanMinutes` 自动执行 `clients[].capture`（协议与参考脚本见 [`capture-plugins.md`](capture-plugins.md)）。常用维护：
  - `tacit raw scan [--client <name>] [--force] [--rescan] [--dry-run]`：手动触发采集；`--rescan` 忽略水位线全量重解析现存源会话并原位更新（不删已消失源的历史归档）；任意端失败以退出码 `1` 报告明细，不阻塞其他端。
  - `tacit raw clear [<id>] [--client <name>] --yes`：严格限定清理本机 `raw/<this-machine>/`（`<id>` 支持 6 位及以上 hex 短句柄或完整规范路径，仍校验本机归属），提交 Git 删除变更并同步更新 `state/capture.db` 与索引；单删时保留 `cursor` 防复活。
  - 删除 `state/capture.db` 后，下次扫描会重读源端并依托 SHA-256 与碰撞规则平稳接管已有归档。
- **服务日志**：仅 `tacit serve` 写入 `logs/tacit-YYYYMMDD.log`（保留 14 天，可经 `/api/logs` 或 Web 设置页查看），绝不记录上下文正文、对话原文或密钥；插件 `stderr` 会记入日志便于排障。
- **索引自愈与重建**：`cache/index.db`（Schema v6，专职索引 `raw/`）与 `cache/vectors.db`（Schema v2，独立 WAL 预归一化向量缓存）打开时各自运行 `PRAGMA quick_check` 与 Schema 版本核对——仅 `index.db` 缺失、版本不符或损坏时只重建文本索引而保留已有向量，仅 `vectors.db` 缺失、版本不符、损坏或模型/维度变化时只重建向量库而保留文本索引；执行 `tacit reindex` 同时重置重建两库并后台补算向量（返回 `transcripts` 数量，绝不动 `state/capture.db`）。

## 5. 排障速查

CLI 退出码：`0` 成功，`1` 运行/服务失败或检出问题，`2` 用法错误（附紧凑用法或命令目录，除 `init`、`serve`、`tray`、`docs`、`help` 外均支持 `--json`）；完整命令与参数目录见 `tacit --help`（源码定义在 [`CliHelp.cs`](../src/TacitContext.Cli/CliHelp.cs)）。常用诊断入口：`tacit status`（双仓同步、`Ahead` 提交数、客户端注入与采集运行状态、向量覆盖率）、`tacit check`（离线格式、死链与 `{expr}` 适用标签校验）、`tacit probe [embedding|decision]`（实测模型端点）及 `tacit sync` / `reindex` / `raw scan|clear`。

| 现象 | 根因与处置 |
| :--- | :--- |
| 启动失败 / 配置报错 | `config.yaml` 含未知键、`clients[].capture` 为空或含空白项、模型只写 `url`/`model` 之一，或多个客户端共用同一 `contextFile` |
| 检索提示 `not configured` 降级 | 至少一个模型未配置；仍返回纯全文或未重排结果，补齐配置后运行 `tacit restart`（原始对话精确词法查找可用 `tacit raw find`） |
| 采集插件失败或无输出 | 运行 `tacit raw scan --client <name> --dry-run --rescan` 看退出码与 `stderr` 摘要，或按 [`capture-plugins.md`](capture-plugins.md) 喂 JSON 独立调试 |
| `tacit restart` / 设置页重启未生效 | 新配置校验或启动失败已自动回退旧配置；查看 `tacit restart` 报错、`tacit status` 与服务日志（改 `server.port` 请重启 `tacit serve` 进程） |
| 模型连通性异常 | 运行 `tacit probe [embedding\|decision] [--json]` 核对端点、模型名与密钥；改环境变量后须重启终端与服务 |
| 他机访问返回 `403` | 来源非私网 IP（`ApiSourceRefused`），或 `Host` 不在直连 IP、本机名（含 `.local`/`.ts.net`）与 `server.allowedHosts` 中 |
| 他机连接超时 | 检查本机防火墙；Windows 管理员 PowerShell 可放行 `18888` 入站（Private Profile），macOS 首次弹窗允许传入连接 |
| 托管区块未更新 | 目标上下文文件非合法 UTF-8，或 `<!-- tacit:begin ... -->` / `<!-- tacit:end -->` 成对标记被破坏（见服务日志） |

## 6. 升级与发布打包

### 升级与校验
升级不触碰 `~/.tacit`。升级前先停服（`tacit service stop` 或停止前台 `tacit serve`），替换完成后启动（`tacit service start`）并跑 `tacit status` 核对版本：
- **Homebrew（macOS / Linux）**：`brew upgrade kearril/tap/tacit`
- **Scoop（Windows）**：`scoop update tacit`
- **手动发行包**：校验 `.sha256`（`sha256sum -c` / `shasum -a 256 -c`）或来源证明（`gh attestation verify <包> --repo kearril/tacit-context`），**清空安装目录**后解压新版。

### 本地打包与自动发布
版本号由 `v*` Git tag 推导（需完整 Git 历史）。本地打包自包含裁剪包（同时产出自包含 `tacit` 与 Rust 托盘伴生程序 `tacit-tray` 并自动审计第三方许可证写入 `THIRD-PARTY-NOTICES.txt`）需 .NET 11 SDK、Rust（MSRV >= 1.90）、Bun、`jq` 与 bash（Windows 用 Git Bash），在目标平台执行：

```bash
build/package.sh <win-x64|osx-arm64|linux-x64|linux-arm64> <输出目录>
build/smoke.sh <输出目录>/tacit
```

仅发布框架依赖版（需 ASP.NET Core 11 运行时）：`dotnet publish src/TacitContext.Cli -c Release -o <输出目录>`（跳过 Web 构建加 `/p:TacitSkipWebBuild=true`）。推送 `v*` tag 自动触发 CI 完成四目标架构测试、打包、冒烟、来源证明与 Release 发布；正式版 tag 自动更新 Homebrew tap 与 Scoop bucket。
