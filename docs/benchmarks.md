# TacitContext 基准测试

仓库内置独立基准工具 `benchmarks/TacitContext.Benchmarks` 与脱敏语料 `benchmarks/corpus/`，用于量化评估本地索引/检索性能以及不同模型配置下的召回与弃答质量。该工具仅用于开发调优与模型选型，不包含在预编译发行包内；真实模型跑分与全量基准不随 `dotnet test` 执行（`tests/TacitContext.Benchmarks.Tests` 仅用小规模进程内替身验证工具逻辑本身）。

## 1. 评测定位与口径

在 TacitContext 的工作流中，Pages 与 Transcripts 默认不注入常驻上下文，而是由主力 Agent 按需主动调用检索工具，再结合卡片精读、元数据过滤（`--since` / `--cwd` / `--client`）、`tacit raw find` 词法查词、沿 `[[slug]]` 跳链或换词多轮补搜获取所需信息。系统自身不做后台生成式总结，也不替主 Agent 回答问题。

基于这一工具定位，本基准测试的口径约定如下：

- **评测单跳地基而非端到端问答**：`regress` 评测的是主力 Agent 发起**单次检索调用**时，工具返回卡片的召回精度、入口覆盖率与弃答可靠性（单次概率多选决策门控设计见 [`design.md`](design.md)）。它与论文或榜单中常见的「LLM 端到端问答得分」度量对象不同，不可直接横向对比。
- **静态裸搜代表真实工作流的下限**：`regress` 全程采用**单轮、无元数据过滤**的裸查询。实际交互中主力 Agent 会先选定管道、叠加过滤条件，并根据首轮命中展开多轮补搜，真实检索成功率高于单轮静态基线。
- **四套检索数据集分工明确**：`own` 验证贴近真实用法的双管道场景（显式区分 `pages` / `raw`）；`coding-raw` 聚焦编码 Agent 真实长对话形态，同时评测会话级、块级行段命中率、决策前召回池覆盖率与零模型 `raw find` 词法回归；`longmemeval` 与 `locomo` 作为纯 `raw` 管道的大规模长对话压力测试，检验在无人工整理 Pages、无前置过滤条件下的单轮底线表现。

| 模式 / 数据集 | 评测角色与对象 | 关键指标 | 数据来源 |
| :--- | :--- | :--- | :--- |
| **`perf`**（本地性能） | 合成语料（500 / 2,000 / 10,000 切块，`1024` 维向量），使用进程内模型替身剥离外部推理耗时，验证本地索引与检索开销 | 冷建/增量同步、`FTS5`、`Hybrid`、`EndToEnd` 的 P50 / P95 延迟与托管堆分配 | 确定性合成 |
| **`regress` · `own`** | **原生双管道场景**：真实 `ContextSearch` 按 `scope: pages` / `scope: raw` 分发至 Pages 或 Transcripts 管道，共 92 题（73 正 / 19 负） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、`Pool@16/20/24/30`、正例误拒、负例弃答 | 仓库内置 `benchmarks/corpus/` |
| **`regress` · `coding-raw`** | **纯 Raw 编码长对话消融**：11 段脱敏多轮编码长对话（单段 100–108 行 4-role JSONL，涵盖多话题漂移、3,000+ 字结构化长回复、单轮 12–18 条真实命令工具调用、跨多日时间戳与前文浅提后文推翻），含 28 道 `raw` 语义查询（23 正带 `#L<from>-<to>` 行区间标注 / 5 负）与 14 道 `raw find` 词法查询（12 正 / 2 负） | 会话级指标、块级 `ChunkRecall@5` / `ChunkHit@1`、决策前 `Pool@16/20/24/30` 与零模型 `raw find` 命中率 / 块级行段命中率 | 仓库内置 `benchmarks/corpus/coding-raw/` |
| **`regress` · `longmemeval`** | **纯 Raw 长对话压测**：LongMemEval-S 全量单层（Transcripts）单轮裸搜与弃答，共 487 题（458 正 / 29 负） | 同 `own`（按目标 session 计分） | Hugging Face `xiaowu0162/longmemeval-cleaned`（`longmemeval_s_cleaned.json`） |
| **`regress` · `locomo`** | **纯 Raw 超长对话排序压测**：LoCoMo 10 段超长对话单轮裸搜，共 1,982 题（全正例，含 446 对抗题） | `Recall@5`、`Hit@1`、`All@5`、`MRR`、`Pool@16/20/24/30`、正例误拒（无负例） | GitHub `snap-research/locomo`（`locomo10.json`） |

除常规会话级指标外，`regress` 报告同时提供三项诊断维度：

- **决策前召回池覆盖率（`Pool@16` / `Pool@20` / `Pool@24` / `Pool@30`）**：在同一轮索引上统计 RRF 融合并按源去重后的前 `K` 个不同会话目标覆盖率，将召回与切块质量从决策模型判断中解耦，用作评估候选池容量的异源覆盖上界（区别于多块受控入池后的实际异源槽数）。
- **块级行段命中率（`ChunkRecall@5` / `ChunkHit@1`）**：对正例中标注了 1-based 行区间 `#L<from>-<to>` 的目标，只要返回切块的 `[LineFrom, LineTo]` 与目标区间存在非空交集（`LineFrom <= tTo && LineTo >= tFrom`）即记为命中，用于区分“命中会话但指错行号”与“精确指中证据段”。
- **零模型 `raw find` 词法回归**：复用同一索引执行精确命令、符号、元数据过滤（`--machine` / `--client` / `--cwd` / `--since`）与 `--any` 词法查词，零模型调用输出会话命中率、块级行段命中率与负例弃答。

## 2. 参考基线

测试环境与模型：Apple Silicon M6（macOS，Release 构建），嵌入模型 `microsoft/harrier-oss-v1-0.6b`（BF16，1024 维；查询与文档均原样编码，未附加额外任务前缀），决策模型 TypeSafe `jev-1.14.0`，默认 `retrieval.abstainThreshold = 0.85`。

### 召回与弃答基线（`regress`，默认 `abstain = 0.85`）

| 数据集 | 样本规模 | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 | `RRF Pool@24` |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 92 题（73 正 / 19 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **94.7%** | 100.0% |
| `coding-raw` | 28 题（23 正 / 5 负） | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **100.0%** | 100.0% |
| `longmemeval` | 487 题（458 正 / 29 负） | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** | **48.3%** | 99.8% |
| `locomo` | 1,982 题（全正例，含 446 对抗题） | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** | — | 99.5% |

- **`coding-raw` 块级与词法指标**：23 道带行区间标注正例的块级 `ChunkRecall@5 = 84.8%`、`ChunkHit@1 = 87.0%`；14 道零模型 `raw find` 词法查询（12 正 / 2 负）会话命中率 `100.0%`、首条命中率 `100.0%`、块级 `ChunkHitRate = 83.3%`、负例弃答 `100.0%`。

### 本地索引与检索性能（`perf`，`1024` 维，warmup=5，iterations=30）

| 切块规模 | 冷建 `SyncCold` | 增量 `SyncInc` | `FTS5` P50 / P95（分配） | `Hybrid` P50 / P95（分配） | `EndToEnd` P50 / P95（分配） |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 500 | 152.7 ms | 7.0 ms | 0.21 / 0.27 ms（43.1 KB） | 1.18 / 1.30 ms（1.10 MB） | 1.34 / 1.43 ms（1.20 MB） |
| 2,000 | 681.5 ms | 33.8 ms | 0.34 / 0.55 ms（43.3 KB） | 4.64 / 4.95 ms（4.17 MB） | 4.68 / 4.96 ms（4.27 MB） |
| 10,000 | 2,857.8 ms | 141.3 ms | 0.88 / 2.14 ms（43.3 KB） | 20.18 / 34.85 ms（20.74 MB） | 19.82 / 20.92 ms（20.84 MB） |

### 结果解读

从 Agent 主动检索工具的使用视角看，上述基线重点体现五个工程特征：

- **高信噪比与首条定锚（零漏检 + 高 `Hit@1` / `MRR`）**：对主动检索工具而言，避免返回看似相关实则跑偏的假线索是首要指标。LongMemEval-S 全量 458 道正例中，返回结果但不含目标的漏检数为 **0（0.0%）**，即只要未弃答便 100% 命中目标会话，首条命中率达 `95.6%`（`MRR 0.965`）；内置 `own` 全 73 道正例达到 `100.0%` 召回与 `1.000` MRR，19 道负例弃答 `94.7%`；`coding-raw` 在多话题漂移、超长回复与前文浅提后文推翻场景下会话全中，块级 `ChunkHit@1` 达 `87.0%`。借助块级精确日期、紧凑工具摘要与时序优先决策指令，`knowledge-update` 首条命中率达 `98.6%`，单会话类目 `Recall@5` 达 `89.7%–98.2%`，LoCoMo `single-hop` 达 `98.3%`、`temporal` 达 `97.5%`。
- **受控多块入池兼顾入口覆盖与多目标集齐**：Raw 决策池采用 24 槽位（16 异源会话保底 + 最多 8 个非重叠同会话第 2 块）与同源 Softmax 概率求和归并，使 LongMemEval-S 多目标全中 `All@5` 达到 `90.0%`，`multi-session` 入口命中 `99.2%`、`temporal-reasoning` 入口命中 `97.6%`，LoCoMo `multi-hop` 入口命中 `96.5%`（`All@5 54.3%`）。实际交互中，主力 Agent 读取首轮命中的锚点与次级行号提示（`Also: #L起-止`）即可直接精读上下文或展开补搜。
- **正例误拒与负例弃答的权衡（默认 `0.85`）**：在 Agent 主动检索流程中，**正例误拒**（把库里实际存在的记录判空，导致 Agent 放弃追查）的代价高于偶尔放行一条边际候选（主力 Agent 阅读卡片即可自行排除）。默认 `0.85` 将 LongMemEval-S 正例误拒压至 `2.6%`、LoCoMo 压至 `4.3%`，把灰色地带留给读卡片的主力 Agent 裁决；若场景更强调对长对话无关查询严格拒答，可下调至 `0.75`（LongMemEval-S 负例弃答升至 `55.2%`，同时 `Recall@5` 维持 `93.0%`、`MRR` `0.950`）。
- **公开数据集的评测边界**：① LoCoMo `open-domain` 依赖对话外常识推理，纯检索单轮召回天然受限（`Recall@5` `72.9%`，命中 `82.6%`）；② LoCoMo `adversarial` 以张冠李戴的虚构前提提问，原数据集仍将可证伪它的原始证据会话标为正例，统一口径下决策模型对其中 `18.2%` 判为「无相关上下文」弃答（拉低汇总 `Recall@5`，但在防误导上属合理拒答），其余 `80.7%` 仍能翻出原始证据供 Agent 证伪；③ LongMemEval-S `single-session-preference` 存在 `10.3%` 保守弃答。
- **毫秒级本地检索支撑多轮交互**：在个人级 10,000 切块规模下，增量索引仅 `141.3 ms`，`Hybrid` / `EndToEnd` 本地检索 P50 约 `20 ms`，纯 FTS5 更是低于 `1 ms`（P95 `2.14 ms`，托管堆分配 `43.3 KB`）。本地存储与检索层不会成为 Agent 多轮换词补搜的延迟瓶颈，整体响应时间主要取决于外部嵌入与决策模型推理（实测 24 槽位决策调用平均耗时 `420–703 ms`）。

<details>
<summary>展开查看完整阈值扫描（0.70–0.90）与按类别拆解表</summary>

#### 弃答阈值扫描（`0.70–0.90`）

| 数据集 | `abstain` | `Recall@5` | `Hit@1` | `All@5` | `MRR` | 正例误拒 | 负例弃答 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `own` | 0.70 / 0.75 / 0.80 / **0.85（默认）** / 0.90 | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **94.7%** |
| `coding-raw` | 0.70 / 0.75 / 0.80 / **0.85（默认）** / 0.90 | **100.0%** | **100.0%** | **100.0%** | **1.000** | **0.0%** | **100.0%** |
| `longmemeval` | 0.70 | 91.9% | 93.0% | 87.8% | 0.939 | 5.2% | 58.6% |
| `longmemeval` | 0.75 | 93.0% | 94.1% | 88.9% | 0.950 | 4.1% | 55.2% |
| `longmemeval` | 0.80 | 94.3% | 95.4% | 90.0% | 0.963 | 2.8% | 48.3% |
| `longmemeval` | **0.85（默认）** | **94.5%** | **95.6%** | **90.0%** | **0.965** | **2.6%** | **48.3%** |
| `longmemeval` | 0.90 | 95.2% | 96.3% | 90.6% | 0.973 | 1.7% | 48.3% |
| `locomo` | 0.70 | 86.0% | 78.0% | 82.4% | 0.827 | 8.6% | — |
| `locomo` | 0.75 | 87.4% | 79.2% | 83.8% | 0.840 | 7.0% | — |
| `locomo` | 0.80 | 88.8% | 80.3% | 85.1% | 0.852 | 5.5% | — |
| `locomo` | **0.85（默认）** | **89.9%** | **81.3%** | **86.3%** | **0.863** | **4.3%** | — |
| `locomo` | 0.90 | 91.0% | 82.2% | 87.4% | 0.873 | 3.1% | — |

#### LongMemEval-S 按类别拆解（`abstain = 0.85`）

「命中」指至少一个目标会话进入前 5，「漏检」指返回结果但不含目标，「弃答」指返回空。

| 类别 | 题数 | `Recall@5` | `Hit@1` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-session-assistant` | 55 | 98.2% | 96.4% | 98.2% | 0.0% | 1.8% | 0% |
| `single-session-user` | 61 | 95.1% | 95.1% | 95.1% | 0.0% | 4.9% | 0% |
| `single-session-preference` | 29 | 89.7% | 82.8% | 89.7% | 0.0% | 10.3% | 0% |
| `knowledge-update` | 70 | 92.9% | 98.6% | 98.6% | 0.0% | 1.4% | 100% |
| `temporal-reasoning` | 125 | 94.0% | 95.2% | 97.6% | 0.0% | 2.4% | 84% |
| `multi-session` | 118 | 95.0% | 97.5% | 99.2% | 0.0% | 0.8% | 100% |
| `abstention`（负例） | 29 | — | — | — | — | 48.3% | — |

#### LoCoMo 按类别拆解（`abstain = 0.85`）

| 类别 | 题数 | `Recall@5` | 命中 | 漏检 | 弃答 | 多目标占比 |
| :--- | ---: | ---: | ---: | ---: | ---: | ---: |
| `single-hop` | 841 | 98.3% | 98.3% | 1.7% | 0.0% | 0% |
| `temporal` | 321 | 97.5% | 97.8% | 1.6% | 0.6% | 9% |
| `adversarial` | 446 | 80.7% | 80.7% | 1.1% | 18.2% | 0% |
| `multi-hop` | 282 | 76.3% | 96.5% | 3.5% | 0.0% | 96% |
| `open-domain` | 92 | 72.9% | 82.6% | 15.2% | 2.2% | 37% |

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

# 3. 单独运行内置 coding-raw 编码长对话消融（零外部下载，含块级、Pool@K 与 raw find 回归）
dotnet run -c Release --project benchmarks/TacitContext.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --datasets coding-raw --abstain 0.85 \
  --save benchmarks/results/coding-raw.json

# 4. 放入公开数据集（默认 benchmarks/.cache/datasets/）后跑默认全量回归（own,longmemeval,locomo）与多阈值扫描
dotnet run -c Release --project benchmarks/TacitContext.Benchmarks -- regress \
  --from-config ~/.tacit/config.yaml --abstain 0.80,0.85
```

- 模型请求响应缓存在 `benchmarks/.cache/model-cache.db`（已忽略提交），嵌入缓存键按归一化端点 URL 与模型名隔离；若同一端点的实时返回向量维度与缓存条目不一致，会自动失效旧缓存并重取写入。多阈值复跑可零额外调用成本复用缓存；传入 `--no-cache` 强制直连。
- `perf` 与 `regress` 严格校验 CLI 参数：未知选项、缺值选项、悬空位置参数及非法数值/区间均向 `stderr` 输出原因并以退出码 `1` 退出。
- 完整选项与公开数据集路径参数见 `dotnet run --project benchmarks/TacitContext.Benchmarks -- --help`。
- 关键参数的对照实验与已放弃方案见 [`benchmarks/experiments.md`](../benchmarks/experiments.md)。
