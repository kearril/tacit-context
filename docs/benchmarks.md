# TacitContext 基准测试

仓库内置独立基准工具 `benchmarks/TacitContext.Benchmarks` 与脱敏语料 `benchmarks/corpus/`，用于量化评估本地索引/检索性能以及不同模型配置下的召回与弃答质量。该工具仅用于开发调优与模型选型，不包含在预编译发行包内；真实模型跑分与全量基准不随 `dotnet test` 执行（`tests/TacitContext.Benchmarks.Tests` 仅用小规模进程内替身验证工具逻辑本身）。

## 1. 评测范围与口径

| 模式 / 数据集 | 评测对象 | 关键指标 | 数据来源 |
| :--- | :--- | :--- | :--- |
| **`perf`**（本地性能） | 合成语料（500 / 2,000 / 10,000 切块，`1024` 维向量），使用进程内模型替身剥离外部推理耗时 | 冷建/增量同步、`FTS5`、`Hybrid`、`EndToEnd` 的 P50 / P95 延迟与托管堆分配 | 确定性合成 |
| **`regress` · `own`** | 真实 `ContextSearch` 独立双管道检索（按 `scope: pages` / `scope: raw` 分发至 Pages 或 Transcripts + 17 选 1 决策门控），共 92 题（73 正 / 19 负） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、正例误拒、负例弃答 | 仓库内置 `benchmarks/corpus/` |
| **`regress` · `longmemeval`** | LongMemEval-S 全量长对话单层（Transcripts）检索与弃答，共 487 题（458 正 / 29 负） | 同上（按目标 session 计分） | Hugging Face `xiaowu0162/longmemeval-cleaned`（`longmemeval_s_cleaned.json`） |
| **`regress` · `locomo`** | LoCoMo 10 段超长对话检索与排序，共 1,982 题（全正例，含 446 对抗题） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、正例误拒（无负例） | GitHub `snap-research/locomo`（`locomo10.json`） |

> **口径说明**：`regress` 评测的是**单轮静态检索的召回与弃答质量**，而非论文或榜单中常见的「LLM 端到端问答得分」，两者不可直接横向对比。在真实 Agentic 工作流中，主力 Agent 可根据首轮返回的精简命中进行多轮换词补搜、沿 `[[slug]]` 跳链或使用 `--fast` 精确查词。关于采用单次 17 选 1 概率决策门控的检索设计见 [`design.md`](design.md)。

## 2. 参考基线

测试环境与模型：Apple Silicon M6（macOS，Release 构建），嵌入模型 `microsoft/harrier-oss-v1-0.6b`（BF16，1024 维；查询与文档均原样编码，未附加额外任务前缀），决策模型 `jev-latest`，默认 `retrieval.abstainThreshold = 0.85`。

### 召回与弃答基线（`regress`，默认 `abstain = 0.85`）

| 数据集 | 样本规模 | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 92 题（73 正 / 19 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **94.7%** |
| `longmemeval` | 487 题（458 正 / 29 负） | **90.1%** | **92.6%** | **84.5%** | **0.935** | **5.5%** | **55.2%** |
| `locomo` | 1,982 题（全正例，含 446 对抗题） | **86.6%** | 78.8% | **82.1%** | **0.839** | **5.5%** | — |

### 本地索引与检索性能（`perf`，`1024` 维，warmup=5，iterations=30）

| 切块规模 | 冷建 `SyncCold` | 增量 `SyncInc` | `FTS5` P50 / P95（分配） | `Hybrid` P50 / P95（分配） | `EndToEnd` P50 / P95（分配） |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 500 | 131.9 ms | 6.8 ms | 0.19 / 0.29 ms（42.2 KB） | 1.09 / 1.62 ms（1.10 MB） | 1.26 / 1.45 ms（1.20 MB） |
| 2,000 | 415.5 ms | 28.0 ms | 0.44 / 1.13 ms（42.4 KB） | 4.44 / 5.12 ms（4.17 MB） | 4.48 / 5.00 ms（4.27 MB） |
| 10,000 | 2,114.5 ms | 135.2 ms | 1.90 / 5.53 ms（42.4 KB） | 19.78 / 32.10 ms（20.74 MB） | 19.93 / 23.74 ms（20.84 MB） |

### 核心观察

- **零漏检与高首条精度**：LongMemEval-S 全量 458 道正例中，返回结果但未命中目标的漏检数为 **0（0.0%）**，只要未弃答即 100% 命中目标会话；内置 `own` 全 73 道正例达到 `100.0%` 召回与 `1.000` MRR，19 道负例弃答 `94.7%`；借助精确会话日期与时序优先决策指令，`knowledge-update` 首条命中率达 `98.6%`，单会话类目 `Recall@5` 达 `93.1%–98.2%`，LoCoMo `single-hop` 达 `96.8%`、`temporal` 达 `93.5%`。
- **主要失分边界**：① 在单轮静态评测下，多目标题要求所有目标会话齐聚前 5，而决策模型优先返回高纯度相关条目、不为凑满 5 条而引入低相关噪音（`multi-session`、`temporal-reasoning` 与 LoCoMo `multi-hop` 至少命中一个目标会话的比例达 `92.4%–95.0%`；实际使用中主力 Agent 阅读首轮命中后可多轮补搜其余线索）；② LoCoMo `open-domain` 依赖对话外常识推理；`adversarial` 把一人经历安到另一人头上，原数据集仍为其标注了原始证据会话，本基准按统一证据检索口径计入正例，决策模型对其中 `19.1%` 判为「无相关上下文」弃答（在汇总 `Recall@5` 中计为未命中，但在检索防误导上属合理拒答）；③ `temporal-reasoning` 存在 `7.2%` 保守弃答。
- **阈值权衡（默认 `0.85`）**：默认 `0.85` 侧重压低正例误拒（LongMemEval-S 与 LoCoMo 均为 `5.5%`），把灰色地带交给主力 Agent 阅读切块裁决；若场景更强调对长对话无关查询严格拒答，可调低至 `0.75`（LongMemEval-S 负例弃答升至 `69.0%`，同时 `Recall@5` 维持 `88.0%`、`MRR` `0.914`）。

<details>
<summary>展开查看完整阈值扫描（0.70–0.90）与按类别拆解表</summary>

#### 弃答阈值扫描（`0.70–0.90`）

| 数据集 | `abstain` | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 0.70 / 0.75 / 0.80 / **0.85（默认）** / 0.90 | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **94.7%** |
| `longmemeval` | 0.70 | 86.9% | 89.5% | 81.4% | 0.904 | 8.7% | 72.4% |
| `longmemeval` | 0.75 | 88.0% | 90.6% | 82.5% | 0.914 | 7.6% | 69.0% |
| `longmemeval` | 0.80 | 88.8% | 91.5% | 83.4% | 0.923 | 6.8% | 58.6% |
| `longmemeval` | **0.85（默认）** | **90.1%** | **92.6%** | **84.5%** | **0.935** | **5.5%** | **55.2%** |
| `longmemeval` | 0.90 | 92.2% | 95.0% | 86.2% | 0.959 | 2.8% | 51.7% |
| `locomo` | 0.70 | 82.5% | 75.4% | 78.1% | 0.802 | 10.3% | — |
| `locomo` | 0.75 | 83.5% | 76.3% | 79.1% | 0.812 | 9.0% | — |
| `locomo` | 0.80 | 85.1% | 77.5% | 80.6% | 0.825 | 7.3% | — |
| `locomo` | **0.85（默认）** | **86.6%** | **78.8%** | **82.1%** | **0.839** | **5.5%** | — |
| `locomo` | 0.90 | 87.9% | 79.7% | 83.3% | 0.850 | 4.2% | — |

#### LongMemEval-S 按类别拆解（`abstain = 0.85`）

「命中」指至少一个目标会话进入前 5，「漏检」指返回结果但不含目标，「弃答」指返回空。

| 类别 | 题数 | `Recall@5` | `Hit@1` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-session-assistant` | 55 | 98.2% | 96.4% | 98.2% | 0.0% | 1.8% | 0% |
| `single-session-user` | 61 | 95.1% | 91.8% | 95.1% | 0.0% | 4.9% | 0% |
| `single-session-preference` | 29 | 93.1% | 86.2% | 93.1% | 0.0% | 6.9% | 0% |
| `knowledge-update` | 70 | 90.7% | 98.6% | 98.6% | 0.0% | 1.4% | 100% |
| `temporal-reasoning` | 125 | 87.9% | 90.4% | 92.8% | 0.0% | 7.2% | 84% |
| `multi-session` | 118 | 85.1% | 91.5% | 92.4% | 0.0% | 7.6% | 100% |
| `abstention`（负例） | 29 | — | — | — | — | 55.2% | — |

#### LoCoMo 按类别拆解（`abstain = 0.85`）

| 类别 | 题数 | `Recall@5` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-hop` | 841 | 96.8% | 96.8% | 2.5% | 0.7% | 0% |
| `temporal` | 321 | 93.5% | 94.4% | 2.8% | 2.8% | 9% |
| `adversarial` | 446 | 78.9% | 78.9% | 2.0% | 19.1% | 0% |
| `multi-hop` | 282 | 70.2% | 95.0% | 3.9% | 1.1% | 96% |
| `open-domain` | 92 | 57.7% | 70.7% | 21.7% | 7.6% | 37% |

</details>

## 3. 内置语料设计

`benchmarks/corpus/` 为完全脱敏、中文为主并混有英文技术术语的语料，含 38 篇三键 Pages（含 `[[slug]]` 互链）、6 段原始对话与 92 条显式标注 `scope: pages` / `scope: raw` 的查询，覆盖五个核心维度：

| 维度 | 题数 | 覆盖类别与验证目标 |
| :--- | ---: | :--- |
| **词面、语义与双语** | 30 | `exact-code`、`paraphrase-zh`、`bilingual`、`cross-field` — 精确代码标识、中文改写、跨语言与跨字段检索 |
| **混淆区分与时序现状** | 25 | `distractor`、`temporal`、`current-state`、`activity-vs-page` — 同主题近邻排序、跨月演进追溯与现行结论区分 |
| **关联与多跳复合** | 10 | `graph-hop`、`multi-hop` — 跨页关联语义检索与双页同进前 5（`All@5`） |
| **Pages 与 Raw 管道** | 8 | `raw-only`、`c-vs-raw` — 仅存于原始对话的细节召回（`scope: raw`）与细节页定位（`scope: pages`） |
| **负例弃答** | 19 | `negative`、`raw-negative` — 未记录主题与同技术栈近邻陷阱的正确拒答 |

## 4. 复现方法

```bash
# 1. 本地索引与检索性能压测（建议 Release 构建）
dotnet run -c Release --project benchmarks/TacitContext.Benchmarks -- perf

# 2. 复用本机 config.yaml 中的模型跑内置语料，并与上次报告对比
dotnet run -c Release --project benchmarks/TacitContext.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --datasets own \
  --baseline benchmarks/results/baseline.json --save benchmarks/results/candidate.json

# 3. 放入公开数据集（默认 benchmarks/.cache/datasets/）后跑全量回归与多阈值扫描
dotnet run -c Release --project benchmarks/TacitContext.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --abstain 0.80,0.85
```

- 模型请求响应自动缓存在 `benchmarks/.cache/model-cache.db`（已忽略提交），多阈值复跑可零额外调用成本复用缓存；传入 `--no-cache` 强制直连。
- 完整选项与公开数据集路径参数见 `dotnet run --project benchmarks/TacitContext.Benchmarks -- --help`。
