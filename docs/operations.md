# TacitContext 运维指南

涵盖数据布局、双仓同步与后台常驻、采集与索引维护、排障速查及发布打包。底层机制见 [`design.md`](design.md)，配置键见 [`configuration.md`](configuration.md)，CLI 参数以 `tacit --help` 为准。

## 1. 数据布局

`TACIT_HOME` 默认 `~/.tacit`：

```text
~/.tacit/
├── config.yaml                 # 配置文件（修改后运行 `tacit restart` 原地重载；改 `server.port` 需重启 `tacit serve`）
├── logs/                       # 按天滚动的服务日志（tacit-YYYYMMDD.log，保留 14 天）
├── state/                      # 本机运行状态（不进 Git）
│   ├── capture.db              # 本机采集水位线 SQLite（client, key, cursor, output；与 cache/ 隔离）
│   ├── journal-context.json    # 待推送的服务写入日志（冲突自动重放用）
│   └── sync-*-paused.txt       # 冲突暂停标记（存在时该仓暂停自动同步）
├── cache/index.db              # 可随时删库重建的派生检索索引（v2-4，含 raw_sessions 表）
├── context/                    # 独立私有 Git 仓：长期提炼上下文
└── raw/                        # 独立私有 Git 仓：原始对话归档
```

双仓直接依托私有 Git 远端承担版本历史与异地容灾，不提供内置 zip / WebDAV 备份。

## 2. 多机同步与后台常驻

### 接入双私有远端
1. 准备两个**空**私有 Git 远端（自建 `git init --bare` 或托管平台空私有仓，勿初始化 README）。
2. 首台机器运行 `tacit init --context-remote <地址> --raw-remote <地址>`（或在现有仓库自行 `git remote add origin`），启动 `tacit serve` 并在网页设置页配好模型后重启（或运行 `tacit sync`）。
3. 其余机器执行相同 `tacit init --context-remote ... --raw-remote ...` 克隆双仓，设置各自不同的 `machine.name` 与本机客户端。

### 非交互认证与冲突恢复
- **认证**：后台同步禁用交互（SSH 强制 `BatchMode=yes`）。SSH 须提前确认主机指纹并在 `~/.ssh/config` 显式写 `IdentityFile`；HTTPS 须先在终端 `git fetch` 缓存凭据；配完跑 `tacit sync` 验证。
- **冲突恢复**（自动重放原理见 [`design.md`](design.md) 第 4 节）：若 `tacit status` 显示某仓暂停并生成 `state/sync-<repo>-paused.txt`，进入对应仓库用原生 `git`（如 `git pull --rebase`）解完冲突或清理遗留锁文件（`.git/index.lock` / 未完成 rebase），再运行 `tacit sync` 即可恢复。

### 后台常驻与环境变量
- `tacit serve` 默认前台运行，由系统服务管理器长期托管：macOS 用 `~/Library/LaunchAgents/*.plist`（`KeepAlive: true`），Linux 用 `systemd --user`（`Restart=on-failure`），Windows 用计划任务或轻量托盘启动器。
- 系统服务管理器通常**不读取**交互式 shell profile（`~/.zshrc` / `~/.bashrc`）；若用 `TACIT_EMBEDDING_API_KEY`、`TACIT_DECISION_API_KEY` 或 `TACIT_HOME` 传入密钥与路径，须在服务单元环境中显式声明，并确保 `PATH` 包含 `git`。

## 3. 采集、日志与索引维护

- **原始对话采集与清理**：启动后与每隔 `raw.scanMinutes` 自动调用已配置 `clients[].capture` 的外部插件（协议与参考脚本见 [`capture-plugins.md`](capture-plugins.md)）。手动维护见 `tacit raw --help`：
  - `tacit raw scan [--client <name>] [--force] [--rescan] [--dry-run]`：按端或全量触发采集；`--rescan` 忽略已存记号全量重解析现存源会话并原位更新（不删已消失源的历史归档）；任意插件失败时输出该端退出码与 `stderr` 摘要并以退出码 `1` 退出，不影响其他端；
  - `tacit raw clear [<id>] [--client <name>] --yes`：严格限定清理本机 `raw/<this-machine>/`（单场、单端或本机全部），提交 Git 删除变更并同步更新 `state/capture.db` 与索引；删单场时保留 `cursor` 防普通扫描复活旧会话；
  - `state/capture.db` 与 `cache/index.db` 严格分家，`tacit reindex` 绝不丢失采集水位线；若手动删除 `state/capture.db`，下次扫描会重读源端并依托 SHA-256 与表内碰撞规则平稳接管已有归档。
- **服务日志**：仅 `tacit serve` 写入 `logs/tacit-YYYYMMDD.log`（保留 14 天，可经 `GET /api/logs` 查看），绝不记录上下文正文、对话原文或模型密钥；插件 `stderr` 会记入日志便于排障。
- **索引自愈与重建**：`cache/index.db` 打开时执行 `PRAGMA quick_check`，损坏自动删库重建；更换嵌入模型或向量维度变化时执行 `tacit reindex` 彻底清库并后台补算向量（不动 `state/capture.db`）。
- **离线校验**：`tacit check [--context <路径>] [--json]` 不依赖运行中的服务检查 `context/` 格式、死链与遗留结构；省略 `--context` 时同步校验 `config.yaml`。

## 4. 排障速查

CLI 退出码：`0` 成功，`1` 运行/服务端失败或检出问题，`2` 用法错误（除 `init`、`serve`、`guide`、`help` 外其余命令均支持 `--json`）。首要诊断入口：`tacit status`（汇总版本、配置/日志路径、双仓同步、模型、上下文与索引嵌入进度、客户端托管状态与上次重启错误）。

| 现象 | 根因与处置 |
| :--- | :--- |
| 启动失败 / 配置报错 | `config.yaml` 含未知/已退役键（如旧版 `server.host`、`clients[].format`）、`clients[].capture` 为空或含空白项、模型只写 `url`/`model` 之一，或多个客户端共用同一 `contextFile` |
| 检索返回 `503 ModelsNotConfigured` | 至少一个模型未配置；在 `config.yaml` 或网页设置页补齐后运行 `tacit restart`（纯词法查原始对话可先用 `tacit raw search --fast`） |
| 采集插件失败或无输出 | 跑 `tacit raw scan --client <name> --dry-run --rescan` 查看该端退出码与 `stderr` 摘要，或按 [`capture-plugins.md`](capture-plugins.md) 直接喂 JSON 独立调试脚本 |
| `tacit restart` / 设置页重启未生效 | 新配置校验或启动失败（如端口被占用）已自动回退旧配置；查看 `tacit restart` 报错、`tacit status` 与服务日志（修改 `server.port` 请直接重启 `tacit serve` 进程） |
| 模型连通性异常 | 运行 `tacit probe [embedding\|decision] [--json]` 核对实际模型名、`url`/`provider`/密钥与耗时；改环境变量后须重启终端与服务 |
| 他机访问返回 `403` | 来源非私网 IP（`ApiSourceRefused`），或 `Host` 不在直连 IP、本机名（含 `.local`/`.ts.net`）及 `server.allowedHosts` 中 |
| 他机连接超时 | 检查本机防火墙；Windows 管理员 PowerShell 执行 `New-NetFirewallRule -DisplayName "TacitContext" -Direction Inbound -Protocol TCP -LocalPort 18888 -Action Allow -Profile Private`（按实际端口/网络配置文件调整）；macOS 首次弹窗允许传入连接 |
| 托管区块未更新 | 目标上下文文件非合法 UTF-8，或 `<!-- tacit:begin ... -->` / `<!-- tacit:end -->` 成对标记被破坏（见服务日志） |

## 5. 升级与发布打包

### 升级与校验
升级不触碰 `~/.tacit`。升级前先停 `tacit serve`，替换完成后重启并运行 `tacit status` 核对版本：
- **Homebrew（macOS / Linux）**：`brew upgrade kearril/tap/tacit`
- **Scoop（Windows）**：`scoop update tacit`
- **手动发行包**：校验 `.sha256`（`sha256sum -c` / `shasum -a 256 -c`）或来源证明（`gh attestation verify <包> --repo kearril/tacit-context`），**清空安装目录**后解压新版。

### 本地打包与自动发布
版本号由 `v*` Git tag 推导（需完整 Git 历史）。本地打包自包含裁剪包需 .NET 11 SDK、Bun、`jq` 与 bash（Windows 用 Git Bash），在目标平台本机执行：

```bash
build/package.sh <win-x64|osx-arm64|linux-x64|linux-arm64> <输出目录>
build/smoke.sh <输出目录>/tacit
```

仅发布框架依赖版（需 ASP.NET Core 11 运行时）：`dotnet publish src/TacitContext.Cli -c Release -o <输出目录>`（跳过 Web 构建加 `/p:TacitSkipWebBuild=true`）。推送 `v*` tag 触发 CI 在三操作系统（四目标架构）测试、打包、冒烟、来源证明并截取 `CHANGELOG.md` 对应节发布 Release；正式版 tag 自动更新 Homebrew tap 与 Scoop bucket。
