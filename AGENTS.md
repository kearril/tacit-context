# AGENTS.md

`TacitContext` 是一个跨客户端个人上下文层（.NET 11 + Bun/React Web 界面）。

## 1. 文档导航

| 文档 | 内容 | 动手前读 |
| :--- | :--- | :--- |
| `docs/design.md` | 系统核心设计：四层模型、`context/` 文件直读与 `raw/` 检索管道、托管区块投影、双仓同步与安全边界 | 改动上下文行为、规则、检索或安全边界 |
| `docs/operations.md` | 数据布局、文件格式速查、环境变量与 `config.yaml` 参数表、多机同步、采集维护、排障与打包 | 改动配置项、文件读写格式、运维行为或发布脚本 |
| `docs/capture-plugins.md` | Capture Plugin Protocol v1.1 契约、参考插件默认粒度与调试方法 | 改动采集插件协议、配置或 `plugins/capture/` |
| `docs/development.md` | 程序集边界、采集插件与前端工程约定、测试接缝与内置措辞约束 | 改动模块、测试、Web 界面或公开文案 |
| `docs/benchmarks.md` | 检索召回与索引性能基准用法、语料口径与实测基线 | 改动基准工具、内置语料或更新基线 |

HTTP API 以 `/api/openapi.json`（快照 `web/openapi.json`）为准，CLI 用法以 `tacit --help` 为准，内置离线文档以 `tacit docs how-to-use` / `tacit docs how-to-search` / `tacit docs how-to-write` 为准，不另写重复文档。

## 2. 验证命令

默认只运行与当前改动直接关联的定向测试，不自动跑全量测试：

```bash
dotnet test tests/TacitContext.Core.Tests                 # 按需替换为 Host.Tests / Cli.Tests / Subprocess.Tests / Benchmarks.Tests
dotnet format --verify-no-changes TacitContext.slnx       # .NET 格式检查
python3 -m unittest discover -s plugins/capture -v        # 参考采集插件测试
cd web && bun run check                                   # 前端类型、Lint、格式、单测与构建
just web-dev                                              # 看 Web 界面效果：独立数据的开发实例（18990）+ Vite（5199），不触碰真实上下文
```

- 改动 HTTP API 契约后，一键刷新 `web/openapi.json`、`web/src/api/schema.ts` 并做前端类型检查：`just api-sync`（等价于 `TACIT_UPDATE_OPENAPI=1 dotnet test tests/TacitContext.Host.Tests --filter "FullyQualifiedName~OpenApiTests"` 后在 `web/` 执行 `bun run generate && bun run typecheck`）。
- 裁剪发行包冒烟验证：先运行 `build/package.sh <rid> <输出目录>` 生成含 `tacit-tray` 的完整发行包，再运行 `build/smoke.sh <输出目录>/tacit`（直接对 `dotnet publish` 目录跑会因缺少 `tacit-tray` 失败）。

## 3. 开发与提交规范

- **模块边界**：程序集职责、可见性与依赖方向见 [`docs/development.md`](docs/development.md) §1；不为内部程序集之间另建公开门面。
- **语言与文风**：代码注释、CLI 输出、内置引导与决策指令统一用英文；`README.md` 与 `CHANGELOG.md` 用英文，`README.zh-CN.md`、`CHANGELOG.zh-CN.md` 与 `docs/` 用简体中文。公开文档使用客观克制的书面技术语言。
- **示例去个人化**：公开文档、源码注释、内置示例与测试夹具不得出现个人主机名、内网地址、私人路径或个人项目名，统一用通用虚构示例（如 `my-app`、`db-migration`、`dev-box`、`workstation`）。
- **前端目标**：Web 界面面向现代桌面浏览器（Baseline Newly Available），不引入重量级 polyfill。
- **同步文档**：合入 `main` 前同步更新受影响的 `docs/` 文档；文档只保留代码里重建不出来的原则、规则与约定。
- **提交与合并**：遵循英文 Conventional Commits（`<type>(<scope>): <summary>`），保持简洁，仅在原因从 diff 看不出时补简短正文；特性分支合入 `main` 采用 `git merge --no-ff`，合并提交标题写作 `chore(merge): <summary>`。
