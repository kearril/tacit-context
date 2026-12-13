# TacitMemory 基准测试

仓库内置独立基准工具 `benchmarks/TacitMemory.Benchmarks` 与脱敏语料 `benchmarks/corpus/`，用于量化评估本地索引/检索性能以及不同模型配置下的召回与弃答质量。该工具仅用于开发调优与模型选型，不包含在预编译发行包内，也不随 `dotnet test` 自动执行。

## 1. 评测范围与口径

| 模式 / 数据集 | 评测对象 | 关键指标 | 数据来源 |
| :--- | :--- | :--- | :--- |
| **`perf`**（本地性能） | 合成语料（500 / 2,000 / 10,000 切块，`1024` 维向量），使用进程内模型替身剥离外部推理耗时 | 冷建/增量同步、`FTS5`、`Hybrid`、`EndToEnd` 的 P50 / P95 延迟与托管堆分配 | 确定性合成 |
| **`regress` · `own`** | 真实 `MemorySearch` 独立双管道检索（按 `scope: pages` / `scope: raw` 分发至 Pages 或 Transcripts + 17 选 1 决策门控），共 92 题（73 正 / 19 负） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、正例误拒、负例弃答 | 仓库内置 `benchmarks/corpus/` |
| **`regress` · `longmemeval`** | LongMemEval-S 全量长对话单层（Transcripts）检索与弃答，共 487 题（458 正 / 29 负） | 同上（按目标 session 计分） | Hugging Face `xiaowu0162/longmemeval-cleaned`（`longmemeval_s_cleaned.json`） |
| **`regress` · `locomo`** | LoCoMo 10 段超长对话检索与排序，共 1,982 题（全正例，含 446 对抗题） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、正例误拒（无负例） | GitHub `snap-research/locomo`（`locomo10.json`） |

> **口径说明**：`regress` 评测的是**检索召回与弃答质量**，而非论文或榜单中常见的「LLM 端到端问答得分」，两者不可直接横向对比。关于取消 Reranker 改用决策模型单次 17 选 1 的架构依据见 [`decisions.md`](decisions.md)。

## 2. 参考基线

测试环境与模型：Apple Silicon M6（macOS，Release 构建），嵌入模型 `qwen3-embedding-0.6b/Q8`，决策模型 `jev-latest`，默认 `retrieval.abstainThreshold = 0.85`。

### 召回与弃答基线（`regress`，默认 `abstain = 0.85`）

| 数据集 | 样本规模 | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 92 题（73 正 / 19 负） | **99.3%** | **100.0%** | 98.6% | **1.000** | **0.0%** | **89.5%** |
| `longmemeval` | 487 题（458 正 / 29 负） | **83.2%** | **88.4%** | 74.7% | **0.893** | **9.4%** | **65.5%** |
| `locomo` | 1,982 题（全正例，含 446 对抗题） | **86.1%** | 81.5% | 81.6% | **0.852** | **6.6%** | — |

### 本地索引与检索性能（`perf`，`1024` 维，warmup=5，iterations=30）

| 切块规模 | 冷建 `SyncCold` | 增量 `SyncInc` | `FTS5` P50 / P95（分配） | `Hybrid` P50 / P95（分配） | `EndToEnd` P50 / P95（分配） |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 500 | 139.1 ms | 6.8 ms | 0.24 / 0.36 ms（54.9 KB） | 1.32 / 1.55 ms（1.16 MB） | 5.12 / 6.57 ms（2.85 MB） |
| 2,000 | 471.5 ms | 30.1 ms | 0.48 / 1.21 ms（55.1 KB） | 4.91 / 6.36 ms（4.35 MB） | 22.88 / 29.35 ms（9.28 MB） |
| 10,000 | 2,493.9 ms | 135.5 ms | 1.89 / 6.05 ms（55.1 KB） | 22.64 / 26.94 ms（21.72 MB） | 133.98 / 202.47 ms（44.19 MB） |

### 核心观察

- **底层召回漏检率极低**：LongMemEval-S 全量 458 道正例中，返回结果但未命中目标的仅 2 题（**0.4%**），其中 4 个子类别漏检率为 0.0%；单会话类目 `Recall@5` 达 90.2%–98.2%，LoCoMo `single-hop` 达 96.4%、`temporal` 达 92.9%。
- **主要失分边界**：① `temporal-reasoning` 常涉及精确日期推算，原始对话切块选项仅标注月份，导致决策模型更倾向保守弃答（但只要未弃答即 100% 命中）；② 多目标题要求所有目标会话齐聚前 5，决策模型通常只返回最相关的几条，至少命中一个目标会话的比例在 90.7%–96.1%；③ LoCoMo 对抗题把一人经历安到另一人头上，决策模型按预期判为「无相关记忆」弃答（22.9%）。
- **默认阈值定在 `0.85`**：在负例弃答不跌落的前提下压低正例误拒，让灰色地带交给主力 Agent 自行阅读切块裁决；进一步放宽到 `0.90` 会令 LongMemEval-S 负例弃答骤降至 55.2%。

<details>
<summary>展开查看完整阈值扫描（0.70–0.90）与按类别拆解表</summary>

#### 弃答阈值扫描（`0.70–0.90`）

| 数据集 | `abstain` | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 0.70 / 0.75 / 0.80 | 99.3% | 100.0% | 98.6% | 1.000 | 0.0% | 94.7% |
| `own` | **0.85（默认）** / 0.90 | **99.3%** | **100.0%** | **98.6%** | **1.000** | **0.0%** | **89.5%** |
| `longmemeval` | 0.70 | 77.0% | 83.0% | 68.8% | 0.834 | 15.5% | 69.0% |
| `longmemeval` | 0.75 | 79.0% | 84.7% | 70.7% | 0.852 | 13.8% | 69.0% |
| `longmemeval` | 0.80 | 80.9% | 86.7% | 72.7% | 0.872 | 11.8% | 65.5% |
| `longmemeval` | **0.85（默认）** | **83.2%** | **88.4%** | **74.7%** | **0.893** | **9.4%** | **65.5%** |
| `longmemeval` | 0.90 | 84.9% | 90.4% | 76.2% | 0.912 | 7.4% | 55.2% |
| `locomo` | 0.70 | 81.2% | 77.6% | 76.8% | 0.809 | 11.9% | — |
| `locomo` | 0.75 | 82.8% | 78.9% | 78.3% | 0.823 | 10.2% | — |
| `locomo` | 0.80 | 84.4% | 80.2% | 79.9% | 0.837 | 8.4% | — |
| `locomo` | **0.85（默认）** | **86.1%** | **81.5%** | **81.6%** | **0.852** | **6.6%** | — |
| `locomo` | 0.90 | 87.4% | 82.8% | 82.8% | 0.865 | 4.9% | — |

#### LongMemEval-S 按类别拆解（`abstain = 0.85`）

「命中」指至少一个目标会话进入前 5，「漏检」指返回结果但不含目标，「弃答」指返回空。

| 类别 | 题数 | `Recall@5` | `Hit@1` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-session-assistant` | 55 | 98.2% | 96.4% | 98.2% | 0.0% | 1.8% | 0% |
| `single-session-user` | 61 | 90.2% | 88.5% | 90.2% | 0.0% | 9.8% | 0% |
| `single-session-preference` | 29 | 86.2% | 82.8% | 86.2% | 3.4% | 10.3% | 0% |
| `knowledge-update` | 70 | 83.6% | 94.3% | 95.7% | 0.0% | 4.3% | 100% |
| `multi-session` | 118 | 80.0% | 90.7% | 90.7% | 0.8% | 8.5% | 100% |
| `temporal-reasoning` | 125 | 75.3% | 80.8% | 84.0% | 0.0% | 16.0% | 84% |
| `abstention`（负例） | 29 | — | — | — | — | 65.5% | — |

#### LoCoMo 按类别拆解（`abstain = 0.85`）

| 类别 | 题数 | `Recall@5` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-hop` | 841 | 96.4% | 96.4% | 2.9% | 0.7% | 0% |
| `temporal` | 321 | 92.9% | 93.8% | 2.5% | 3.7% | 9% |
| `multi-hop` | 282 | 72.4% | 96.1% | 2.1% | 1.8% | 96% |
| `open-domain` | 92 | 64.4% | 77.2% | 17.4% | 5.4% | 37% |
| `adversarial` | 446 | 74.7% | 74.7% | 2.5% | 22.9% | 0% |

</details>

## 3. 内置语料设计

`benchmarks/corpus/` 为完全脱敏、中文为主并混有英文技术术语的语料，含 38 篇三键 Pages（含 `[[slug]]` 互链）、6 段原始对话与 92 条显式标注 `scope: pages` / `scope: raw` 的查询，覆盖五个核心维度：

| 维度 | 题数 | 覆盖类别与验证目标 |
| :--- | ---: | :--- |
| **词面、语义与双语** | 30 | `exact-code`、`paraphrase-zh`、`bilingual`、`cross-field`、`filtered` — 精确代码标识、中文改写、跨语言、跨字段与范围检索 |
| **混淆区分与时序现状** | 25 | `distractor`、`temporal`、`current-state`、`activity-vs-page` — 同主题近邻排序、跨月演进追溯与现行结论区分 |
| **关联与多跳复合** | 10 | `graph-hop`、`multi-hop` — 跨页关联语义检索与双页同进前 5（`All@5`） |
| **Pages 与 Raw 管道** | 8 | `raw-only`、`c-vs-raw` — 仅存于原始对话的细节召回（`scope: raw`）与细节页定位（`scope: pages`） |
| **负例弃答** | 19 | `negative`、`raw-negative` — 未记录主题与同技术栈近邻陷阱的正确拒答 |

## 4. 复现方法

```bash
# 1. 本地索引与检索性能压测（建议 Release 构建）
dotnet run -c Release --project benchmarks/TacitMemory.Benchmarks -- perf

# 2. 复用本机 config.yaml 中的模型跑内置语料，并与上次报告对比
dotnet run -c Release --project benchmarks/TacitMemory.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --datasets own \
  --baseline benchmarks/results/baseline.json --save benchmarks/results/candidate.json

# 3. 放入公开数据集（默认 benchmarks/.cache/datasets/）后跑全量回归与多阈值扫描
dotnet run -c Release --project benchmarks/TacitMemory.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --abstain 0.80,0.85
```

- 模型请求响应自动缓存在 `benchmarks/.cache/model-cache.db`（已忽略提交），多阈值复跑可零额外调用成本复用缓存；传入 `--no-cache` 强制直连。
- 完整选项与公开数据集路径参数见 `dotnet run --project benchmarks/TacitMemory.Benchmarks -- --help`。
