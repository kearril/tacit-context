# 更新日志

[English](CHANGELOG.md) · **简体中文**

自 `1.0.0` 起所有用户可感知的变更记录于此。格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 并遵循[语义化版本](https://semver.org/lang/zh-CN/)。

每个正式版本使用 `## <版本号> - <日期>` 标题，待发布内容记在 `## 未发布` 下。主版本与次版本开头附一句导语，破坏性变更与升级步骤置于顶部 `> [!IMPORTANT]` 提示块，条目按 `新增`、`变更`、`弃用`、`移除`、`修复`、`安全` 分组。

## 2.6.1 - 2027-01-02

### 变更
- **独立向量缓存与万级检索提速（Schema v6）**：将向量独立存放于 `cache/vectors.db` 并启用进程内向量与词频索引，使万级切块本地检索提速超 10 倍、堆分配降低近 99%；首次升级自动重建文本索引并初始化向量缓存而不影响 `state/capture.db` 水位线，此后重建文本索引可保留已缓存向量，且 `raw find` 词法检索排除合成上下文前缀。
- **空闲断块、首尾工具采样与更干净的词法召回**：在原始会话间隔 1 小时时自动断块并保留长排查轮次的首尾工具命令，避免单条超长回复挤占同会话其余回合，同时恢复独立数字检索并消除合成角色标签与极高频词噪音。
- **同日时分标注与直答优先排序**：为 `raw search` 候选补充本地 `HH:mm` 时间，优先返回直接回答问题的片段，仅在较新记录推翻旧结论时优先较新时间。
- **全库词频加权的 `raw search` 摘录与中英断句对齐**：320 字长块预览按词项稀有度与查询覆盖选窗，超长回合切块与摘录截断统一按中英文句末、停顿标点或空格对齐边界。
- **`raw locate` 改为按回合直扫原始对话**：直接读取目标会话 JSONL 按逻辑回合匹配并输出覆盖关键词的最短行区间，消除索引同步延迟，并在 `--sort relevance` 下按会话内词频加权排序。
- **改进 `raw search` 词法分词与英文停用词过滤**：将带标点的非中文词拆分为独立词项并过滤高频英文功能词，全过滤时自动回退保留原词，减少英文长问句的噪声候选。

### 修复
- **Windows 系统托盘高 DPI 清晰显示**：为 `tacit-tray.exe` 内嵌 Per-Monitor V2 高 DPI 清单并辅以运行时兜底，消除高分屏与跨显示器缩放下的托盘菜单与弹窗模糊。

## 2.6.0 - 2026-12-31

将 `context/` 层统一为 CLI 纯只读与原生文件编辑，把检索索引与双模型能力专用于 `raw/` 历史会话，并升级 Pages 与 Workstreams 的分组目录、双向导航与 Web 控制台视图。

### 新增
- **Pages 主线折叠目录与筛选（`tacit page list` / `GET /api/pages`）**：默认按主线折叠汇总关联页数与主线摘要并展开独立页，新增互斥选项 `--ws <主线>`（展开单主线关联页）与 `--all`（扁平去重展示全部页面并附行尾 `[ws]` 标签），统一输出裸 `<slug>` 与完整摘要。
- **Web 控制台主线状态接口（`PUT /api/workstreams/{name}/status`）**：支持直接切换 `active` / `paused` / `done` 并一键修正缺失或非法状态，在原样保留其余页头与正文的前提下自动提交并刷新托管区块。

### 变更
- **页面与主线阅读卡片升级（`tacit page show` / `tacit ws show`）**：`page show` 顶部固定展示标题、更新日期与摘要，底部按需附带有效出链与反链；`ws show` 补回状态与摘要头部，并将关联页面统一为裸 `<slug>` 列表。
- **派生索引专职服务 `raw/`（Schema v3）**：`cache/index.db` 与 `tacit reindex` / `POST /api/reindex` 仅索引与汇报原始会话，升级启动时自动无损重建且不影响 `state/capture.db` 水位线；修改 `pages/` 仅提交同步，不再触发 Embedding 调用或客户端托管区块刷新。
- **Web 控制台 Pages、Workstreams 与概览升级**：Pages 列表改为单行展示并附带多主线标签与主线/独立页筛选，详情页分区展示可点击的出链与反链；Workstreams 详情页支持识别并一键修复缺失状态；概览页向量覆盖圆环在零会话时显示空态占位。
- **托管区块与内置离线指南对齐（`tacit docs`）**：统一以直接编辑文件维护 `persona.md`、`workstreams/` 与 `pages/`，在 `how-to-use` 补充定期整理 `pages/` 与主线状态的维护节奏，并对齐 `how-to-search`、`how-to-write` 与常驻托管区块中的命令签名与重载边界。
- **`raw locate` 单会话紧凑输出与 `raw outline` / `raw show` 精简**：`raw locate` 改为顶部输出单行会话头、条目仅保留完整 `#L` 句柄与跨日差异日期并在空结果提示填入真实短句柄；移除 `raw outline` 末尾静态提示行与 `raw show` 单条截断提示里的多余 `--full`。
- **统一 `raw` 会话 ID 校验与请求体字段护栏**：`raw show` / `outline` / `locate` / `clear` 统一对非法 ID、路径穿越与不支持的 `#L` 范围返回 HTTP `400` 与 CLI 退出码 `2`（`raw clear` 先校验 ID 再检查 `--yes`），并为其余顶层 HTTP JSON 请求体全部启用未知字段拒收。

### 移除
- **Pages 语义检索与旧图谱接口**：移除 `tacit page search`、`POST /api/pages/search`、`GET /api/graph` 及 `tacit page list` 的 `--verbose` / `--limit` 选项。
- **CLI 主线写入命令与对应接口**：移除 `tacit ws new`、`tacit ws update`、`POST /api/workstreams` 与 `PUT /api/workstreams/{name}`，统一改由直接编辑 `workstreams/<name>.md` 维护。
- **冗余 `raw` CLI 参数**：移除 `tacit raw list --month`（及 `GET /api/raw` 的 `month` 参数，统一使用本地时区 `--since` / `--until`）与 CLI `tacit raw show` 的 `--from` / `--to` / `--limit`（统一使用 `#L<from>[-<to>]` 与 `--tail`，HTTP `GET /api/raw/lines` 保留分页参数）。

### 修复
- **`raw search` 长块摘录锚点偏移**：长会话块的 320 字 `Match:` 预览改用自然语言多词最密滑窗，并仅在命中工具摘要时锚向 `[N tools]` 占位符，避免被前半段孤立词或工具占位符拉偏。
- **`omp` 采集插件动作记录与噪声过滤**：补充采集 `eval` 工具调用摘要，并过滤助手回复中的纯标点或伴随工具调用的单字符占位文本。

## 2.5.2 - 2026-12-28

> [!NOTE]
> 如果旧版本通过 `--tray` 同时注册了系统后台服务（例如 Windows 计划任务 `\TacitContext\Service`），更新二进制后执行一次 `tacit service uninstall && tacit service install --tray` 即可切换为纯托盘托管模式；使用不带 `--tray` 的 `tacit service install` 的无头服务器无需改动。

### 变更
- **三端托盘登录自启解耦**：Windows、macOS 与 Linux 上的 `tacit service install --tray` 和「开机自启」勾选框现在只管理 `tacit-tray` 登录自启，不再安装或卸载系统后台服务，也不会隐式启停后端或改变退出按钮行为。
- **Windows 无黑窗口与即时响应**：`tacit-tray.exe` 改为直接无窗口拉起 `tacit.exe serve`，消除停服轮询时的数秒卡顿，启动前先探测状态避免闪现「已停止」，并在启停/重启时立即显示「正在启动… / 正在停止… / 正在重启…」。
- **Windows 非阻塞通知与错误日志**：更新与错误提示由阻塞菜单的弹窗改为原生右下角横幅通知，弹出期间菜单可正常操作、点击横幅可打开下载页，并将托盘异常写入 `logs/tray.log`。

### 修复
- **Windows 悬停提示与自启项校验**：修复状态变化后托盘悬停提示停留在初始文案的问题；空值、格式损坏或指向已删文件的 Windows 自启项不再误报为已启用，并确保 `tacit service uninstall` 能清理残留条目。
- **Windows 默认数据目录一致**：`tacit-tray` 优先按 `USERPROFILE`（其次 `HOME`）解析默认 `~/.tacit`，与 CLI 在 Git Bash / MSYS2 等环境中的行为保持一致。
- **重启过渡态与超时回收**：托盘托管重启全程保持显示「正在重启…」，启动超时未就绪时自动回收残留子进程。

## 2.5.1 - 2026-12-28

### 修复
- **Windows 托盘启动误报端口被占用**：放宽本机回环连接超时并区分响应超时分类，避免服务未启动时误判为端口冲突而无法自动拉起服务。
- **Windows 托盘程序图标缺失**：为 `tacit-tray.exe` 嵌入 TacitContext 产品图标，使资源管理器、任务管理器和启动项正常显示品牌图标。
- **Windows 盘符根目录非 ASCII 数据路径崩溃**：修复 `TACIT_HOME` 位于盘符根目录下中文等非 ASCII 目录时托盘后台线程崩溃的问题。
- **macOS 27 右上角菜单栏图标不显示**：`~/Applications/TacitContext.app` 改为直接指向 `tacit-tray` 可执行文件，自定义 `TACIT_HOME` 改用 `LSEnvironment` 传入并在安装时刷新 LaunchServices 缓存，确保菜单栏图标正常挂载。

## 2.5.0 - 2026-12-28

新增跨平台系统托盘、用户级后台服务与自动初始化，补齐长对话渐进精读和短句柄，全面焕新 Nord 浅/深色 Web 控制台并升级 Raw 检索与脱敏规则。

### 新增
- **跨平台系统托盘（`tacit-tray`）**：随三端发行包提供原生托盘程序（Linux 零 GTK 依赖），支持自动识别后台服务状态、菜单中英文自适应、快捷打开控制台/目录/日志与原生更新弹窗，并提供 `tacit tray` 与 `tacit service install --tray` 登录自启（macOS 同步生成 `~/Applications/TacitContext.app` 快捷壳）。
- **用户级后台服务管理（`tacit service`）**：支持 macOS、Linux 与 Windows 免提权注册、启停、重启与状态查询，并新增仅限本机回环的优雅停服接口 `POST /api/shutdown`。
- **首次启动自动初始化**：`tacit service install` 与 `tacit-tray` 在缺少 `config.yaml` 时自动初始化数据目录与双私有 Git 仓库，失败详情记录至 `logs/tray-init.log` 并在托盘 Tooltip 提示。
- **渐进式长对话精读（`tacit raw outline` / `raw show --around`）**：新增按逻辑轮次折叠的零模型会话目录，支持围绕命中行扩读并折叠超长输出与连续工具调用。
- **单会话定位与增强词法检索（`tacit raw locate` / `raw find`）**：新增单会话全量命中列表，`raw find` 支持 ASCII 词尾前缀通配、同会话命中计数与 `Tool:` 行内展示。
- **确定性 8 位短句柄（`raw:<hash8>`）**：原始会话检索、列表与命令默认展示 8 位短句柄并兼容完整路径，歧义前缀返回 `409` 与候选列表。
- **语义检索置信度与次级锚点（`tacit raw search`）**：结果卡片首位展示整数置信百分比，并在同会话存在强相关次级块时附注 `Also: #L起-止`。
- **采集运行状态可观测**：持久化记录各客户端最近扫描时间、新会话落盘时间与脱敏报错，在 `tacit status`、Web 概览页与客户端卡片中展示并直达日志。
- **内置使用手册（`tacit docs how-to-use`）**：新增面向新用户的离线系统概览与日常用法手册，并更新客户端托管区块引导 Agent 按需读取。
- **交互终端排版与进度指示**：交互终端下启用语义图标、`tacit status` 向量进度条、中文对齐无框表格、轻度着色与慢命令转圈计时，管道与 `--json` 输出保持纯文本。

### 变更
- **Web 控制台全面焕新**：采用 Nord 浅/深色配色，概览页重构为含活跃热力图、向量覆盖圆环、快捷操作、客户端卡片与分段占比矩阵的单屏仪表盘，设置页改为分组侧边栏与悬浮提示，版本号移至顶栏独立更新胶囊。
- **Web 阅读、移动端适配与加载体验**：补齐代码高亮、KaTeX 公式、外链标识与右侧悬浮导航，支持手机竖屏底部导航、单栏列表/详情切换与热力图横向滚动，并通过按需懒加载加快切页与首屏加载。
- **模型未配置时的检索降级**：`page search` 与 `raw search` 在未配置嵌入或决策模型时自动退回可用路径并在 `notes` 注明原因，不再返回 `503`。
- **Raw 派生索引升级至 Schema v2 与检索优化**：按逻辑回合切块并改善长会话多块定位与召回，升级启动时自动无损重建 `cache/index.db`，不影响 `state/capture.db` 水位线。
- **raw 采集脱敏改用 Gitleaks 规则集**：补齐常见 token、Authorization 头、URL 账密与短赋值等凭据规则，脱敏失败时跳过该端本轮采集且不推进水位线。
- **两层 `help` 布局与 `tacit docs` 命令组**：`tacit --help` 平铺全量命令与核心签名，组帮助直接展示子命令参数，离线文档统一迁至 `tacit docs how-to-use` / `how-to-search` / `how-to-write`。

### 移除
- **`context/` 侧密钥检测与相关参数**：移除 workstream 写入拦截、`tacit check` 密钥巡检、`--confirm-no-secret` 与 HTTP 请求字段 `confirmNoSecret`。
- **`tacit guide` 命令组**：由 `tacit docs how-to-*` 替代，旧调用按未知命令返回退出码 2。

### 修复
- **参考采集插件丢弃 Shell 命令文本**：修复 `claude.py`、`omp.py` 与 `antigravity.py` 在同时存在描述与命令时丢弃真实命令行的问题。
- **`--until` 过滤漏掉跨日长会话**：将 `raw list`、`raw search` 与 `raw find` 的时间过滤统一为区间相交匹配，避免跨日会话被截止日期误滤。
- **Web 详情页正文横向溢出**：修复宽代码块或表格撑宽详情容器、导致正文段落无法在视口内折行的问题。
- **采集插件 `stderr` 脱敏与网页扫描反馈**：插件报错写入日志与状态前执行脱敏，Web 扫描提示同步统计新增与更新会话数并直接提示失败原因。
- **托盘重启服务失效**：修复托盘托管模式下点击「重启服务」只停止而不重新拉起后台服务的问题。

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
