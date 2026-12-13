# AGENTS.md

`TacitContext` 是一个跨客户端个人上下文层（.NET 11 + Bun/React Web 界面）。

## 1. 文档导航

| 文档 | 内容 | 动手前读 |
| :--- | :--- | :--- |
| `docs/design.md` | 系统行为：四层上下文、独立双管道检索、原生编辑与主线写入、托管区块注入与安全边界 | 改动上下文行为、规则、检索或安全边界 |
| `docs/decisions.md` | 当前有效的设计决定、理由与未选方案 | 改动会推翻或绕开既有决定 |
| `docs/configuration.md` | 环境变量与 `config.yaml` 全部配置项及校验规则 | 改动配置项或校验逻辑 |
| `docs/context-files.md` | `context/` 与 `raw/` 双仓目录结构、Markdown 与 JSONL 文件格式 | 改动文件读写、脱敏或解析格式 |
| `docs/operations.md` | 数据布局、双仓 Git 同步、原始会话采集、日志、排障与发布打包 | 改动运维行为、采集、同步或发布脚本 |
| `docs/capture-plugins.md` | Capture Plugin Protocol v1 契约、参考插件默认粒度与调试方法 | 改动采集插件协议、配置或 `plugins/capture/` |
| `docs/development.md` | 代码地图、测试接缝、内置措辞/UI 约定与易混术语速查 | 改动模块、测试、Web 界面或公开文案 |
| `docs/benchmarks.md` | 检索召回与索引性能基准用法、语料口径与实测基线 | 改动基准工具、内置语料或更新基线 |
| `docs/migration-v2.md` | v1 仓库迁至 v2 的手工改写规则与 `tacit check` 验收步骤 | 改动迁移格式检查或执行 v1→v2 迁移 |

HTTP API 以 `/api/openapi.json`（快照 `web/openapi.json`）为准，CLI 用法以 `tacit --help` 为准，给 agent 的写入指南以 `tacit guide` 为准，不另写重复文档。

## 2. 验证命令

默认只运行与当前改动直接关联的定向测试，不自动跑全量测试：

```bash
dotnet test tests/TacitContext.Core.Tests                 # 按需替换为 Host.Tests / Cli.Tests / Benchmarks.Tests
dotnet format --verify-no-changes TacitContext.slnx       # .NET 格式检查
python3 -m unittest discover -s plugins/capture -v        # 参考采集插件测试
cd web && bun run check                                   # 前端类型、ESLint、Prettier、Vitest 与构建
just web-dev                                              # 看 Web 界面效果：独立数据的开发实例（18990）+ Vite（5199），不触碰真实上下文
```

- 改动 HTTP API 契约后，更新并验证 OpenAPI 快照：
  `TACIT_UPDATE_OPENAPI=1 dotnet test tests/TacitContext.Host.Tests --filter "FullyQualifiedName~OpenApiTests"`
- 裁剪发行包冒烟验证：`build/smoke.sh <发布目录>`；macOS 首次跑 Host/CLI 测试需添加 `127.0.0.2` 回环别名（详见 `docs/development.md`）。

## 3. 开发与提交规范

- **模块边界**：`Core` 承载全部行为，类型保持 `internal`，经 `InternalsVisibleTo` 只对 `Host`、`Cli`（程序集 `tacit`）、`Benchmarks` 与测试开放；`Host` 只做 HTTP 端点与 API 契约（`TacitHost`、`TacitApi`），同样只对 `Cli` 与测试开放；`Cli` 除离线命令（`init`、`check`、`guide`、`probe`、`help`）与 `serve` 外只经 HTTP 调用服务。不为这些程序集之间的调用另建公开门面。
- **语言与文风**：代码注释、CLI 输出、内置引导与决策指令统一用英文；`README.md` 用英文，`README.zh-CN.md` 与 `docs/` 用简体中文，`CHANGELOG.md` 中英双语。公开文档使用客观克制的书面技术语言，核心术语以 `docs/development.md`「易混术语速查」为准。
- **示例去个人化**：公开文档、源码注释、内置示例与测试夹具不得出现个人主机名、内网地址、私人路径或个人项目名，统一用通用虚构示例（如 `my-app`、`db-migration`、`dev-box`、`workstation`）。
- **前端目标**：Web 界面面向现代桌面浏览器（Baseline Newly Available），不引入重量级 polyfill。
- **同步文档**：合入 `main` 前同步更新受影响的 `docs/` 文档；推翻既有决定时就地改写 `docs/decisions.md`，不保留取代链。文档只保留代码里重建不出来的理由、规则与地图。
- **提交与合并**：遵循英文 Conventional Commits（`<type>(<scope>): <summary>`），保持简洁，仅在原因从 diff 看不出时补简短正文；特性分支合入 `main` 采用 `git merge --no-ff`，合并提交标题写作 `chore(merge): <summary>`。
