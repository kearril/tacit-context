# 更新日志

[English](CHANGELOG.md) · **简体中文**

自 `1.0.0` 起所有用户可感知的变更记录于此。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 并遵循[语义化版本](https://semver.org/lang/zh-CN/)。

每个正式版本使用 `## <版本号> - <日期>` 标题，待发布内容记在 `## 未发布` 下。主版本与次版本开头附一句导语，破坏性变更与升级步骤置于顶部 `> [!IMPORTANT]` 提示块，条目按 `新增`、`变更`、`弃用`、`移除`、`修复`、`安全` 分组。

## 未发布

### 新增
- **跨平台轻量系统托盘伴生应用（`tacit-tray`）**：随三端发行包并排提供原生 Rust 托盘伴生程序（Linux 使用纯 Rust `ksni` 后端，零 GTK 依赖），支持五态混合附着识别（`Service` / `Tray` / `External` / `Stopped` / `Conflict`）、一键打开 Web 控制台/数据目录/日志、托盘侧低频更新检查、`tacit tray [--no-autostart]` 启动入口以及 `tacit service install --tray` 登录自启集成（macOS 同步生成本机免公证 `~/Applications/TacitContext.app` 快捷壳）。
- **跨平台用户级后台常驻服务管理（`tacit service`）**：新增 `tacit service install [--no-start] [--tray]`、`uninstall`、`start`、`stop`、`restart` 与 `status`，三端免提权管理 macOS `LaunchAgent`、Linux `systemd --user` 与 Windows 计划任务并自动归一 Homebrew/Scoop 稳定路径，同时补齐仅限本机回环的优雅停服接口（`POST /api/shutdown`）与 `GET /api/status` 进程归属字段（`pid`、`managed`）。
- **渐进式长对话精读（`tacit raw outline` 与 `tacit raw show --around` / `--full`）**：新增独立 `tacit raw outline <id> [--full]` 生成按轮次折叠的零模型会话目录，`tacit raw show` 支持围绕命中行按逻辑轮次扩读、12,000 字总输出预算与超长单条头尾折叠，并默认折叠连续工具调用且内联前 3 条摘要预览（`GET /api/raw/lines` 仍保持原始 JSONL 无损）。
- **单会话定位与增强词法检索（`tacit raw locate` 与 `tacit raw find`）**：新增独立 `tacit raw locate <id> <query>`（`POST /api/raw/locate`，`--sort lines|relevance`）在单会话内不按会话去重列出全部命中切块；`tacit raw find` 支持未加引号的 ASCII 词尾前缀通配（`prefix*`）、跨会话结果附注 `+N more in session`（`sessionHits`）以及命中工具摘要时内联显示 `Tool:` 行（`matchedTool`）。
- **确定性 8 位十六进制短句柄（`raw:<hash8>`）**：原始会话检索、列表与交互默认展示 8 位短句柄（碰撞时自动延长），`raw outline`、`raw locate`、`raw show`、`raw clear` 与对应 HTTP API 同时兼容 6 位及以上短前缀与完整规范路径，歧义前缀返回 `409` 并列出候选会话。
- **内置使用说明文档（`tacit docs how-to-use`）**：新增面向新用户上手讲解的离线手册，并更新客户端托管区块引导 Agent 在用户询问用法时优先读取。
- **原始对话语义检索置信度与次级锚点（`tacit raw search`）**：结果卡片首位透出整数置信百分比，并在同会话存在高置信次级证据块时附注 `Also: #L起-止`（JSON 同步返回可选 `secondaryRange`）。
- **交互终端视觉排版与慢命令进度指示**：在交互终端下启用语义状态图标、`tacit status` 向量嵌入进度条、支持中文双宽对齐的带表头无框表格（含 `tacit raw list`）、检索结果与 `tacit raw show` 轻度着色，以及慢命令 `stderr` 转圈计时，同时保持管道、`TERM=dumb` 与 `--json` 的紧凑纯文本输出不变。
- **采集运行可观测性（`tacit status` 与 Web 控制台）**：持久化记录各采集客户端的最近扫描时间、最近成功时间、最近新会话落盘时间与脱敏后的末次报错摘要，并在 `tacit status`、概览页设备状态卡通知条与客户端卡片中直观展示异常并直达日志排障。

### 变更
- **`page search` 与 `raw search` 支持无模型与单模型优雅降级**：未配置嵌入或决策模型时不再返回 `503`，自动走可用词法或向量路径并在 `notes` 中区分 `not configured` 与 `unavailable` 原因。
- **Web 概览页重构为单屏数据仪表盘**：以半年活跃热力图、设备运行状态与向量覆盖圆环、已接入客户端卡片、记忆积累趋势与会话分布图替代原有 3D 星图，并将同步、扫描、重建索引与重启快捷操作迁入设备状态卡，移除顶栏状态胶囊。
- **Web 概览页设备状态卡精简重组并新增顶栏版本更新胶囊**：移除卡片内的同步、模型中栏与版本号，改为机器名、四枚快捷图标按钮、三列运行摘要、可点击切换的使用提示条与全高向量覆盖圆环；版本号移至顶栏右侧独立胶囊并支持点击检查更新。
- **Web 概览页切换流畅度与首屏加载优化**：将热力图提示合并为单一共享委托实例，热切回概览页跳过缓存数字与图表重播，并启用路由按需懒加载且将图表与 Markdown 依赖移出首屏预加载。
- **Web 概览页记忆分布交互矩阵与圆形快捷按钮**：将原有会话分布环形图替换为分段占比条与可交互排行列表，设备状态卡四枚快捷操作按钮统一为圆形玻璃样式。
- **Web 设置页重构为分组侧边栏与悬浮提示**：合并双栏卡片为单页分组导航与独立内容区（支持 Hash 深链定位与顶部未保存状态浮条），次要说明收进轻量悬浮提示图标。
- **Web 配色方案切换为 Nord（Snow Storm / Polar Night）**：浅色与深色主题令牌、热力图蓝青渐变、图表序列与代码语法高亮统一迁移至 Nord 色系，并同步调整徽标阴影色相与文本对比度。
- **Web 控制台新增手机与窄屏基础适配**：手机竖屏下主导航停靠底部居中悬浮并预留安全区与通知避让间距，`Pages`、`Persona`、`Workstreams`、`Raw` 四页改为列表与详情单栏切换，概览页热力图支持横向滚动并自动定位最新周次，同时修复窄屏下操作按钮、弹窗、关联标签与设置页保存浮条的裁切问题。
- **系统托盘菜单本地化、精简状态行与更新结果弹窗**：`tacit-tray` 随系统语言自动切换中/英，状态行精简为单行状态与版本号且将端口和归属信息保留在 Hover Tooltip，启停合并为单个动态菜单项，手动检查更新改为通过原生弹窗或通知直接反馈结果。
- **Web 上下文阅读与导航升级**：为 Markdown 正文补齐按需代码语法高亮、KaTeX 数学公式与外链标识，新增右侧悬浮目录与 Raw 全会话提问跨页导航，同时优化 Pages 关联弹层、Raw 超长提问折叠与 Workstreams 紧凑日志列及倒序切换。
- **Web 全站基础控件圆角与表面质感统一**：统一按钮、输入框、选择框、浮层与对话框的圆角层级、阴影质感与过渡动效，提升浅色与深色主题下的界面一致性。
- **raw 采集脱敏改用嵌入式 Gitleaks 规则集**：宿主在落盘前通过 Picket 加载 Gitleaks 默认规则与本地补充规则统一检测并打码，补齐 Context7 `ctx7sk-`、Authorization 头、URL 账密与短赋值等形态；解码命中整行替换，脱敏失败时跳过该客户端本轮采集且不推进水位线。
- **两层 `help` 结构与 `tacit docs how-to-*` 命令重命名**：`tacit --help` 直接平铺全量命令与核心签名，组帮助（`tacit <group> --help`）直接展示各子命令参数而组级报错保持精简；离线文档统一为 `tacit docs how-to-use` / `how-to-search` / `how-to-write` 并移除旧 `tacit guide` 命令组。
- **Raw 派生索引升级至 Schema v2（自动无损重建）**：按逻辑回合切块并前置局部提问锚点、拆分为独立 `pages_fts` 与加权三栏 `raw_fts`、记录切块级精确日期并将单块工具索引上限提升至 1,500 字；启动升级时自动重建 `cache/index.db`，绝不触碰 `state/capture.db` 水位线。
- **Raw 语义检索多块受控入池与同源概率归并**：双通道各自按单会话上限召回并采用陡峭 RRF 融合，以 24 槽位（16 异源会话保底 + 非重叠同会话第 2 块）附切块级日期与紧凑工具摘要送检，决策后对同源多块 Softmax 概率求和排序，兼顾长对话块级定位精度与多目标召回。

### 移除
- **`context/` 侧的密钥检测**：移除 workstream 写入前凭据拦截与 `tacit check` 密钥巡检，删除 `--confirm-no-secret` 与请求字段 `confirmNoSecret`（旧调用按未知参数或未知字段拒绝）。

### 修复
- **参考采集插件丢弃 Shell 命令文本**：修复 `claude.py`、`omp.py` 与 `antigravity.py` 在工具调用同时包含描述与命令时优先写入泛化描述而丢弃具体命令行的问题，统一优先保留真实命令文本。
- **`--until` 时间过滤漏掉跨日长会话**：将 `tacit raw list`、`raw search` 与 `raw find` 的 `--since`/`--until` 统一改为会话时间区间与目标区间相交匹配，避免跨越多日的长对话被截止时间误滤。
- **Web 详情页正文横向溢出不折行**：修复 Raw 对话回放及 Pages、Workstreams、Persona 详情页在包含宽代码块或宽表格时，整页段落被撑宽向右溢出视口的问题。
- **采集插件 `stderr` 脱敏与网页扫描提示反馈**：插件 `stderr` 写入服务日志与状态摘要前统一执行凭据脱敏；Web 快捷「扫描会话」提示同步统计新增与更新会话数，遇插件失败直接点名报错。

## 2.4.0 - 2026-12-24

新增非对称嵌入查询前缀、收紧 `tacit raw list` 时间过滤与默认条数，补充 `tacit raw show` 翻页提示并精修离线 Agent 引导参考卡。

### 新增
- **非对称嵌入查询前缀（`models.embedding.queryPrefix`）**：支持在 `config.yaml` 或 Web 设置页为 `Qwen3-Embedding`、`E5-instruct`、`harrier-oss` 等非对称嵌入模型配置可选查询侧前缀（保留首尾空格与换行）；仅作用于查询侧，修改不重算文档向量。
- **`tacit raw list`（`GET /api/raw`）支持 `--until` 与总数返回**：可配合 `--since` 限定会话时间区间，接口新增 `total` 字段以便截断输出时显示匹配总数（`Showing 20 of N sessions`）。
- **`tacit raw show` 截断尾部翻页提示**：纯文本输出后仍有未读行时追加一行翻页提示，标明剩余行数与可直接使用的 `#L` / `--tail` 参数（`--json` 不变）。
- **0 命中与无模型降级提示**：`tacit raw find` 无命中或无可索引词时在 `notes` 中给出简明补救建议；未配置模型导致 `page search` / `raw search` 不可用时同步提示改用 `tacit page list --verbose` 或 `tacit raw find`。

### 变更
- **`tacit raw list` 默认限制为 20 条**：未传 `--limit` 时仅输出最近活跃的 20 条会话（`GET /api/raw` 不传 `limit` 仍返回全量供 Web 界面筛选）。
- **精修 `tacit guide` 参考卡与 `## Workstreams` 作用域说明**：`guide search` 将 `tacit raw search` 置于 `raw find` 之前、突出 `tacit page list --verbose` 并说明 `raw list` 标题漂移边界；`guide write` 补齐严格 YAML 页头键、`persona.md` 语法、主线直改与在线/离线边界；托管区块标明 `## Workstreams` 仅列活跃主线。

### 修复
- **Windows 版 `tacit.exe` 仍显示旧版图标**：同步更新内嵌 CLI 图标资源（`16–256 px` 全档尺寸）为当前新版品牌图标。
- **零参数命令静默忽略多余参数**：`tacit guide search`、`tacit guide write` 与 `tacit serve` 收到多余位置参数或未知 flag 时改为返回退出码 2 且 `stdout` 为空。

## 2.3.2 - 2026-12-24

### 新增
- **CLI 用法报错自愈**：输入未知顶层命令时附带根命令目录，已知命令缺少参数或传入非法选项时直接在 `stderr` 输出紧凑的 `Usage`、`Arguments` 与 `Options`。

### 变更
- **将 `tacit guide` 拆分为 `search` 与 `write`**：`guide` 升级为命令组提供两份精炼离线参考卡，直接运行裸 `tacit guide` 返回退出码 2 并列出两个子命令。
- **精简客户端托管区块**：移除 `## Context` 中的内联命令与局部参数提示，改由简洁原则按需引导至 `tacit guide search` 与 `tacit guide write`，并将顶部标记简化为 `<!-- tacit:begin managed by TacitContext; do not edit here -->`。

## 2.3.1 - 2026-12-23

### 修复
- **3D 概览星图加载崩溃**：锁定 3D 图谱依赖至稳定版本，修复上游回归错误（`e.resetCountdown is not a function`）导致的 Web 概览页渲染崩溃。

## 2.3.0 - 2026-12-23

引入独立的零模型词法查找命令 `tacit raw find`，强化页面与主线关联引导，并修复长期运行的子进程句柄泄露。

> [!IMPORTANT]
> **破坏性变更：** 移除 `tacit raw search --fast` 与 `POST /api/raw/search` 的 `fast` 字段，统一由 `tacit raw find`（`POST /api/raw/find`）替代。托管区块与内置引导会自动切换，无需修改配置。

### 新增
- **独立词法查找命令（`tacit raw find` / `POST /api/raw/find`）**：零模型全文检索，默认要求所有空白分词同块命中（支持 `"双引号短语"`、3 字以上中文相邻匹配与 `--any`），按最近活跃倒序返回（`--sort relevance` 切 BM25），优先正文命中块并聚焦重叠窗口。

### 变更
- **强化页面与主线关联引导**：托管区块与 `tacit guide` 现引导 Agent 在新建或更新页面后顺手将 `[[slug]]` 链接到相关页面与主线持久小节。

### 移除
- **`tacit raw search --fast` 与 `POST /api/raw/search` 的 `fast` 字段**：由 `tacit raw find`（`POST /api/raw/find`）替代。

### 修复
- **常驻服务子进程句柄泄露**：`tacit serve` 后台 Git 同步与采集扫描在退出、报错、超时或取消后立即释放标准流句柄，并避免卡死插件在大量 `stdin` 写入时跳过超时中止。

## 2.2.0 - 2026-12-16

发布 Web UI 2.0（含 3D 星海概览）、新增 `tacit page show`，并将采集插件协议升级至 v1.1。

> [!IMPORTANT]
> **破坏性变更：** 移除 `clients[].sessionsDir`（采集插件协议升级至 v1.1），同时移除 `/api/activity/*` 及旧 Web 路由 `/about` 与 `/settings/logs`。
> **升级步骤：** 删除 `config.yaml` 中的 `sessionsDir` 键，并同步更新本地复制的参考插件（`claude.py`、`omp.py`、`antigravity.py`）；配置中的未知键会导致校验失败。

### 新增
- **只读上下文图 API（`GET /api/graph`）**：为概览图返回页面、主线与已索引原始会话数据。
- **Web UI 2.0**：重建浅色/深色控制台，新增 GPU 合批 3D 粒子星海概览（动效默认关闭）、新版 `Persona`/`Workstreams`/`Pages`/`Raw` 视图、统一 Bento `Settings` 页与新版品牌及客户端图标。
- **`tacit page show <slug>`**：打印不含 frontmatter 的页面正文（`--json` 返回完整页面文档）。

### 变更
- **精简 `tacit page list` 与 `tacit ws show`**：`page list` 默认输出紧凑的 `路径  日期  标题` 行（`--verbose` 恢复行数与摘要）；`ws show` 剥离 frontmatter 并省略已在末尾展开的纯 wikilink `## References` 小节。
- **同步 Agent 提示与帮助**：托管区块、`tacit guide` 与 `tacit help` 补全 `tacit page show` 与 `tacit raw show`。

### 移除
- **`clients[].sessionsDir`（采集插件协议 v1.1）**：数据源发现完全交由插件处理（`stdin` `version` 改为 `"1.1"`），参考插件默认读取客户端标准目录并支持 `--sessions-dir <路径>`。
- **`/api/activity/*` 与旧 Web 路由**：`/api/activity/days` 与 `/api/activity/{date}` 由 `GET /api/graph` 替代，`/about` 与 `/settings/logs` 并入 `/settings`。

### 修复
- **设置页离开前提示未保存更改**：设置页存在未保存修改时，经顶部导航离开会弹出确认框而非静默丢弃。
- **未知 Workstream 状态展示**：`status` 不在 `active`/`paused`/`done` 范围内的主线在 Web 界面显示“未知状态”徽标，选择任一状态即可就地修正。

## 2.1.1 - 2026-12-14

### 变更
- **大幅缩短 CLI 冷启动耗时**：发行版默认启用 ReadyToRun 预编译并取消单文件启动期解压，典型命令延迟缩短约 5 倍（macOS 上 `tacit status` 由 ~180–190 ms 降至 ~35–37 ms）。
- **本地回环请求跳过系统代理探测**：CLI 请求 `127.0.0.1` 不再触发系统代理查询，消除 Windows 启用系统代理时的额外启动开销。

## 2.1.0 - 2026-12-14

项目更名为 TacitContext，拆分 Pages 与 Raw 独立检索双管道，推出插件化原始对话采集并重建轻量化双主题 Web 控制台。

> [!IMPORTANT]
> **破坏性变更：** 项目更名为 **TacitContext**（`memory/` → `context/`、`memory.path` → `context.path`）；混池 `tacit search` 拆分为 `page search` 与 `raw search`；`pages/` 收敛为三键常青文件直接编辑；内置采集解析器改为外部 `clients[].capture` 插件；移除 v1 历史兼容。
> **升级步骤：** 将 `~/.tacit/memory` 重命名为 `~/.tacit/context`，更新 `config.yaml`（`context.path` 与 `clients[].capture`），并从 `plugins/capture/` 复制所需参考插件。

### 新增
- **`tacit raw search` / `list` / `show` 升级**：新增元数据前置过滤（`--machine`、`--client`、`--cwd`、`--since`、`--until`）、零模型 `--fast` 词法快搜、时序偏好精排、三路拆分切块，以及支持 `--to`/`--tail` 与连续 `[N tools]` 折叠的 Markdown `raw show` 输出。
- **Raw 维护命令补齐**：`tacit raw scan` 新增 `--client`、`--rescan` 与分端报错明细；新增限定本机的 `tacit raw clear [<id>] [--client <name>] --yes`（`POST /api/raw/clear`）。
- **Pages 上下文检索与引用页联动**：Pages 检索自动拼接 `title` + `summary` 前缀并返回精确行号（`#L<from>-<to>`）与 `Links:`；`tacit ws show` 自动展开正文引用的 `[[slug]]` 页面摘要。
- **统一 CLI 体验、`tacit restart` 与更强的 `tacit check`**：新增进程内重载 `tacit restart`，全命令统一 `--json`，丰富 `tacit status`，并在 `tacit check` 强制校验三键页头、`[[slug]]` 死链与凭据泄露。
- **轻量化双主题 Web 控制台重建**：以 `shadcn/ui` + Tailwind CSS v4 重建浅色/深色/跟随系统桌面控制台，涵盖 7 个固定视图（`Overview`、`Persona`、`Workstreams`、`Pages`、`Raw`、`Settings`、`About`）。

### 变更
- **更名为 TacitContext 与 `context/` 仓库**：项目更名为 **TacitContext**（CLI 仍为 `tacit`），主仓目录由 `memory/` 改为 `context/`，配置键由 `memory.path` 改为 `context.path`。
- **常青三键 Pages 与原生文件编辑**：`pages/<slug>.md` 页头收敛为 `title`、`summary`、`updated`，移除 `tacit page new/update/corroborate/supersede/history/get` 与写前模型门控，改为直接编辑并跑 `tacit check`。
- **独立 Pages / Raw 检索双管道**：移除混池 `tacit search`（`POST /api/search`），改为 `tacit page search`（`POST /api/pages/search`）与 `tacit raw search`（`POST /api/raw/search`）。
- **原始对话插件化采集（`clients[].capture`）**：以 Capture Plugin Protocol v1、三份零依赖 Python 3 参考插件（`claude.py`、`omp.py`、`antigravity.py`）与 `state/capture.db` 水位线取代内置解析器与 `clients[].format`。

### 移除
- **v1 历史兼容**：清理已退役的 v1 写入回放分支、历史提交兼容解析与旧目录结构检查。

## 2.0.1 - 2026-12-12

> [!IMPORTANT]
> **破坏性变更：** 以只读 `tacit persona <domain>` 替代 `tacit rules`/`review`，退役 `candidates.md` 审批流与 Persona 查重，并以 `tacit ws new`/`update` 替代 `tacit ws set`/`log`/`status`。

### 变更
- **单层只读 Persona CLI**：以 `tacit persona <domain> [--client <name>]` 替代 `tacit rules` 与 `tacit review`。
- **退役 `candidates.md` 候选审批流**：移除 `candidates.md` 暂存审批、Persona 查重、`/api/rules*`、`/api/candidates*` 与今日页待审板；领域过滤迁至 `GET /api/persona/{domain}`。
- **主线 CLI 与写入 API 简化**：以原子化的 `tacit ws new`/`update`（`POST /api/workstreams`、`PUT /api/workstreams/{name}`）替代 `ws set`/`log`/`status`，`ws list` 按 `active` → `paused` → `done` 分组展示。
- **`persona.md` 与主线自定义节直接编辑**：直接编辑文件后经 `tacit check` 校验并由文件监听自动刷新与提交；离线 `tacit guide` 输出解析后的 `memory/` 路径。
- **主线 `## Log` 上限收紧至 4 条**：滚动保留条数由 10 条降为 4 条（历史记录留存于 Git）。
- **旧仓库平滑兼容**：`tacit check` 忽略残留 `candidates.md`，冲突重放跳过已退役规则记录并继续兼容旧主线记录。

## 2.0.0 - 2026-12-10

v2 架构级大版本：重构为双 Git 仓白盒记忆、纯 CLI 与托管区块、单次决策门控检索、多端原始对话自动采集与纸面书桌 Web 界面。

> [!IMPORTANT]
> **破坏性变更：** 以 `tacit` CLI 与托管上下文区块取代 MCP 服务端与 Skill 链接，移除 `models.reranker`、登录密码与内置 zip/WebDAV 备份，并调整仓库目录布局与 `config.yaml`。
> **升级步骤：** 将现有 v1 数据迁移至 v2 目录布局、更新 `config.yaml` 并用 `tacit check` 验收。

### 新增
- **双仓四层记忆**：将长期提炼记忆（`memory/`：画像、主线、扁平细节页）与脱敏原始对话（`raw/`）拆分为两个独立私有 Git 仓库。
- **1 步写前查重与凭据硬拦截**：新建细节页与规则前执行单次查重并拦截疑似凭据。
- **多端原始对话自动采集**：后台自动采集 Claude Code、Oh My Pi（`omp`）与 Antigravity（`agy`），提取原生标题、过滤子代理噪音并强制脱敏。
- **全新纸面书桌 Web 界面**：重构为今天、记忆、设置三页，配折角纸页图标、本地字体与可配置 WebGL2 纸面引擎。
- **四架构预编译发布**：新增原生 `linux-arm64` 发行包（与 `osx-arm64`、`win-x64`、`linux-x64` 并列）并自动更新 Homebrew 与 Scoop。

### 变更
- **纯 CLI 与托管上下文区块**：以 `tacit` CLI 命令与支持 `{machine,client|client}` 过滤的 `<!-- tacit:begin ... -->` 托管区块取代本地 MCP 与 Skill 链接。
- **移除 Reranker，改用双层混合检索**：移除 `models.reranker`，将至多 16 条候选切块与 `none` 交给决策模型单次打分（默认 `abstainThreshold = 0.85`）。
- **私网开箱即用配置**：移除登录密码、内置备份与外部提示词覆盖；仅放行本机与私网来源，支持模型留空启动、网页直测与进程内重启。
- **更新检查免触发 GitHub API 限流**：改由服务端解析 GitHub `releases/latest` 跳转并缓存 5 小时。

## 1.1.0 - 2026-11-22

新增显式页面演进（`supersedes`）、1-hop 图扩展检索、透明检索追踪界面与两层自适应门控。

### 新增
- **显式页面演进（`supersedes`）与 1-hop 图扩展检索**：细节页支持无环校验的 `supersedes` 页头，`recall` 沿 `supersedes` 与 `related` 执行有界 1-hop 扩展并标注已推翻状态。
- **透明检索追踪与演进浏览界面**：检索追踪展示图扩展徽标、已推翻状态、原始分与最终分及截断原因；细节页展示「被以下页面取代」「取代的页面」「相关页面」链接。
- **92 条查询基准扩展**：扩充压力查询与 `supersedes` 链，本地 `Qwen3-0.6B` 参考基线升至 100.0% Recall@5、0.967 MRR 与 52.9% 负例拒答率。

### 变更
- **现行决定与细节页优先排序**：活跃替代页优先于已推翻旧页，通用检索中细节页优先于单行活动且仅对活动施加温和时间衰减。
- **两层自适应门控**：`retrieval.minRerankScore` 默认值由 `0.001` 升至 `0.20`，并引入相对最佳分截断与活动槽位上限。

## 1.0.1 - 2026-11-22

### 新增
- **自动更新包管理器渠道**：正式版 tag 发布时自动更新 Homebrew tap 与 Scoop bucket。
- **检索与性能基准套件**：新增仓库内基准工具（`recall` 与 `perf`）、38 页 / 78 查询内置语料与 `docs/benchmarks.md`。
- **文档完善**：补充 Homebrew / Scoop 升级说明、辅助模型方案及性能基准参考数据。

### 变更
- **本地向量检索与索引同步提速**：改用零拷贝流式 SIMD 余弦扫描与批量索引同步，10,000 单元检索 P50 缩短约 4 倍（至 ~7.7 ms），单次查询内存分配由 ~46 MB 降至 ~33 KB。

## 1.0.0 - 2026-11-21

TacitMemory 首个正式公开版本，面向 AI 编码客户端的本地优先、白盒个人记忆系统。

### 新增
- **结构化 Markdown 记忆**：基于 `~/.tacit/memory` 纯文本 Git 仓库维护画像、主线、细节页与按月活动记录。
- **跨客户端 MCP 服务**：单个本地常驻 HTTP 服务支持多客户端并发读写，内置一键绑定与 Skill 生成。
- **混合检索与整理**：本地全文、向量与重排检索，配合辅助模型判断与定期整理流程。
- **Web 管理界面**：内置仪表盘、检索追踪、记忆浏览、提示词编辑与可视化配置页。
- **备份与多机同步**：支持本地自动备份、WebDAV 远端备份与基于 Git 的多机同步。
- **三平台预编译包**：提供 `win-x64`、`osx-arm64`、`linux-x64` 自包含发行包，附 SHA-256 校验与构建来源证明。
