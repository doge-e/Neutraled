# Project Model 决策登记（Task117-A 草案）

| 字段 | 值 |
|---|---|
| 状态 | **Proposed — Not Approved — Not Frozen** |
| 契约 | `docs/contracts/PROJECT_MODEL.md`（`nls-project-model/0.2.1-proposed`） |
| 基线 commit | `8c9aca443d239e6017cd280d48a5ae1dff8bd869`（origin/main，2026-12-07 核对）；修订对照 `task/p2-r2-task117-project-model-contract` 上一版 `9570698` |
| 分类口径 | **A** = 实施者可依既定架构原则决定；**B** = 需与既有契约协调；**C** = 需 Owner 裁定 |

> 本文件是草案的一部分，不构成批准。A 类只需在实现评审中确认；B 类由 ChatGPT/契约 owner 在统一审查中处理；C 类必须由项目 Owner 书面裁定后才能冻结本契约。
>
> **来源可复核性（P2-R3）**：本文件引用的 `docs/contracts/NLS_LANGUAGE_UNIT.md`、`docs/ROADMAP.md`、`docs/PROJECT_DEFINITION.md` 均**不在 `origin/main`**（两份未跟踪、`ROADMAP.md` 仅在未推送的 `task/p1-r2-r3` 分支），因此行号与内容均不能从公开远端复核；版本、哈希与复核条件见 `PROJECT_MODEL.md` §1.3。

## A. 实施者可决定的普通技术细节

| ID | 决策 | 推荐 | 理由 |
|---|---|---|---|
| A-01 | 项目文件名与项目根定义 | 固定 `project.json`；项目根 = 含该文件的目录；不向上搜索 | 与 `docs/PROJECT_DEFINITION.md` §6 的目录规划一致（**本地不可复核，见 PROJECT_MODEL.md §1.3**）；避免「隐式找到父项目」的歧义 |
| A-02 | JSON 字段命名风格 | camelCase（`schemaVersion`、`displayName`、`gameRoot`、`autoDetectDataSource`） | 与本仓库既有 `mod.json`/`installed.json` 约定一致；大小写敏感、无同义变体 |
| A-03 | 未知字段策略 | 读取保留、写回原样；未知字段不参与装载决策 | 向前兼容的最小代价方案；与「read + preserve unknown fields」既有口径一致（`ROADMAP.md:209`，**本地不可复核，见 PROJECT_MODEL.md §1.3**） |
| A-04 | 路径分隔符规范化 | 内部统一 `/`；读入接受 `\`；写回写 `/` | 跨工具比较稳定，避免混合分隔符产生假 diff |
| A-05 | 数据源解析顺序 | 显式 `dataWin` → `<gameRoot>/data.win` → Steam 布局探测（仅 `kind=steam` 且 `gameRoot` 缺省） | 显式优先、隐式兜底；探测保持只读 |
| A-06 | 诊断码命名 | `nls-proj-*`，category=`project`，location 用 JSON Pointer | 复用 `nls-diagnostic/1.0.0-proposed` §6.1 的前缀体系与 pointer 位置约定 |
| A-07 | `--project-check` 副作用 | 默认零写盘：不写项目、不写注册表、不建缓存 | 「检查」不应改变被检查对象；与既有「只读诊断」承诺一致 |
| A-08 | `id` 字符集 | 小写 ASCII，首字符字母/数字，允许 `._-`，1–64 字符 | 可安全用于文件名/锁名/缓存键；避免 Unicode 归一化歧义 |
| A-09 | `displayName` 约束 | 1–128 字符、非纯空白、无控制字符、可 Unicode | 显示用途，不参与身份与路径 |
| A-10 | 示例粒度 | 最小 + 完整 + 外部游戏根有效样本（3 个有效）+ 7 个定向无效样本（版本/穿越/UNC/盘符相对/mods 绝对/mods 单前导分隔符/custom 缺路径） | 覆盖合法最小、全量、项目外游戏根、版本拒绝与五类路径/数据源拒绝，均为可机器判定场景 |
| A-11 | 保存原子性 | 写同目录临时文件 → 刷新 → 替换目标；失败不破坏原文件 | 避免半写文件；具体实现（`File.Replace` 或 `MoveFileEx`）留实现决定 |
| A-12 | `settings` 默认值处理 | 默认值只在内存生效，不因默认而回写文件 | 避免打开一次就产生 diff；与 A-03 同源 |

## B. 需要与既有契约协调的事项

| ID | 冲突/协调点 | 位置 | 影响字段 | 最小解决方案 | 来源状态 |
|---|---|---|---|---|---|
| B-01 | `project.json` 的 `schemaVersion` 既有表述是**整数 1**，本草案推荐**字符串 `"1.0"`** | `docs/contracts/NLS_LANGUAGE_UNIT.md:379`、`:143`（版本矩阵测试把「小数/指数/字符串/null/负数」视为确定性诊断对象） | `schemaVersion`；Schema `pattern`；Task122 迁移 | 二选一并在 NLU §7 与本契约同步：推荐「字符串为规范写入形态，整数 1 仅作 legacy 读形态」；若 Owner 选择整数，则本 Schema 的 `pattern` 改为整数 `const 1`，示例重写 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-02 | 版本判定「唯一实现」归 Task121，117-A 读层只做结构解析 | `docs/contracts/NLS_LANGUAGE_UNIT.md:385`、BL-09 `docs/contracts/NLS_LANGUAGE_UNIT.md:136-143` | 117-A/121 接口 | 117-A 只判定「形态是否可解析」，语义判定（缺失/未知 minor/更高 major）调用 121 的单一函数；在 121 契约中登记该函数边界 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-03 | 项目锁：NLU BL-08 要求「`project.json` 双写者」取锁，锁协议未批准 | `docs/contracts/NLS_LANGUAGE_UNIT.md:129-130`；锁协议草案见本地报告（句柄唯一所有权，未入库） | 写路径、`nls-proj-io-locked` | 本契约只声明「写必须持项目锁」，不定义协议；锁协议单独契约化（`docs/contracts/PROJECT_LOCK.md` 候选）后由 117-A 引用 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-04 | 诊断 location 用 `file+pointer` | `docs/contracts/NLS_LANGUAGE_UNIT.md:356` | 全部 project 诊断 | 无冲突；本契约按 pointer 约定实现，无需改 NLU | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-05 | 新库目录/程序集命名候选 | `docs/PROJECT_DEFINITION.md:88`（`project/Neutraled.Project`、`ntl-project`、`net9.0`） | T2-1 写范围 | 该文件本身是未跟踪的 Proposed 草案，不在 origin/main；T2-1 排期时再确认，本任务不建代码 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-06 | 示例存放位置 | `docs/PROJECT_DEFINITION.md:80-81` 规划把示例放仓库根 `examples/`；本草案放 `docs/contracts/examples/` | 示例路径、G1 契约文件计数 | 统一放 `docs/contracts/examples/`（契约与示例同目录，避免根 `examples/` 与用户本地未跟踪目录混用）；同步更新 PD §6 表 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-07 | `ROADMAP.md:209-210` 的 T2-2/T2-3 已规划 `project.json v1` 与 `--project-check`，字段未定义 | `docs/ROADMAP.md:209-210,242,256,270` | T2-2/T2-3 实现范围 | 本契约作为字段来源；T2-2 实现时不得另立字段名或语义；若实现需要偏离，先改契约 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-08 | Gate 词表 | `docs/PROJECT_DEFINITION.md` §9、`docs/contracts/NLS_LANGUAGE_UNIT.md` §8 | 本文件状态表述 | 无冲突；本文件只达到「契约文件存在」，未冻结、未实现就绪 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-09 | 仓库卫生：`.ntl/`、`reports/`、`docs/reviews/` 未在 `.gitignore` | `.gitignore`（main 版 101 行，grep `\\.ntl` 无命中） | 仓库卫生、项目运行数据、报告策略 | 后续治理任务补 `/.ntl/`（仓库自身项目根）、`/reports/`、`/docs/reviews/`；本任务不修改 `.gitignore`（任务书禁止改现有文件） | `origin/main` 可复核（`.gitignore` 101 行） |
| B-10 | GameData 所有权与 Project 生命周期类型命名 | `docs/contracts/NLS_LANGUAGE_UNIT.md` BL-01（`:64`）、BL-02（`:74`）（本地不可复核，见 PROJECT_MODEL.md §1.3） | §2 术语、§9.1 所有权表 | 本契约取「宿主拥有 GameData 进程级缓存」「Project 为会话容器」；NLU 称 v1 中 EditorDocument 保留 GameData 所有权与 Dispose 责任，并定义 Project/ProjectSnapshot/ProjectSession/ProjectContext 四型。117-A 实现前由 120/121 契约统一命名与所有权；本契约先以 B-10 登记差异，不宣称已对齐 | 本地不可复核（PROJECT_MODEL.md §1.3） |
| B-11 | 诊断排序键与 NLU 信封全序不一致 | `docs/contracts/NLS_LANGUAGE_UNIT.md:359` 与 `:365`（两处自相矛盾）（本地不可复核，见 PROJECT_MODEL.md §1.3） | §7.1 排序 | NLU:365 为 `(file, span.start ?? 0, code, message)`，NLU:359 为 `(file, span.start ?? pointer ?? "", code, message)`；project.json 无 span，本契约暂以 pointer 作次键。由 Task121 统一排序实现时裁定，不改写 NLU | 本地不可复核（PROJECT_MODEL.md §1.3） |

## C. 需要 Owner 裁定的关键方向

> 每项给出：推荐、可行替代、产品影响、受影响 Task、不裁后果。全部**未裁定**。

### C-01 `schemaVersion` 的最终形态（字符串 vs 整数）

- **推荐**：字符串 `"major.minor"`（`"1.0"`），整数 `1` 仅作 legacy 读形态。
- **替代**：整数主版本（`1`），次版本另设字段；或整数 `1` 单值、语义变更才升。
- **产品影响**：字符串能表达兼容次版本（`"1.3"`），并为未来「保留未知 minor + warning」提供载体；整数方案无法区分次版本，未来兼容只能靠新增字段，迁移成本更高。
- **调用顺序**：读层必须在 Schema 之前完成整数 `1` 的 legacy 归一，否则 Schema 的 `type: string` 会先拒绝（`PROJECT_MODEL.md` §5.2 阶段 1）；三种形态的兼容影响见 §5.5。
- **受影响 Task**：117-A（读层）、121（版本判定）、122（迁移器）、Schema 与示例。
- **不裁后果**：Schema `pattern`、示例、NLU §7 版本表三方继续不一致；Task121/122 无法冻结版本判定；本契约无法冻结。

### C-02 数据源引用方式与自动探测（安全 vs 便利）

- **推荐**：项目文件保存「引用」（`kind` + 可选 `gameRoot` 绝对路径），默认**不自动探测**；探测仅在 `settings.autoDetectDataSource = true` 时只读执行。
- **替代**：完全禁止绝对路径（只允许 Steam 相对推导）；或默认自动探测（打开即找游戏）。
- **产品影响**：绝对路径让项目在换机/换库后失效，但支持非 Steam 自建安装；默认探测提升易用性，但让「打开项目」依赖机器状态，也让只读检查产生隐式 IO。
- **路径规则**：三类路径字段的基准、允许根与绝对路径规则见 `PROJECT_MODEL.md` §6.1；本项目外游戏安装的绝对路径是允许用例。
- **受影响 Task**：117-A（路径语义）、120（ProjectContext 数据源视图）、121（诊断）。
- **不裁后果**：换机可移植性与「打开即可用」目标冲突未决；路径校验的 error/warning 分配无法定稿。

### C-03 项目根与 `.ntl/` 的位置

- **推荐**：项目根 = 含 `project.json` 的目录；`.ntl/` 位于项目根下，**不**入版本控制。
- **替代**：`.ntl/` 放用户数据目录（`<UserData>/Neutraled/projects/<id>/`），保持项目目录纯净。
- **产品影响**：项目内 `.ntl/` 便于拷贝/备份/隔离，但容易被误提交；用户目录方案更干净，但项目移动后缓存丢失、且引入「id → 目录」映射的权限与清理问题。
- **受影响 Task**：117-A、120（多项目）、121/122（锁与缓存位置）、未来的缓存/审计契约。
- **不裁后果**：锁、审计、缓存三者的落点无法定稿；`.gitignore` 该忽略什么无法确定。

### C-04 写回策略：保留未知字段逐字段更新 vs 完全重写

- **推荐**：保留未知字段、只更新已知字段与显式改动；不重排键、不格式化重写。
- **替代**：规范化完全重写（排序键、统一缩进），未知字段保留但布局重排。
- **产品影响**：逐字段更新让 diff 最小、便于 review；完全重写更统一但产生大量无关 diff，且会破坏用户手工布局。
- **受影响 Task**：117-A（保存）、121/122（迁移）、未来 Studio 保存。
- **不裁后果**：保存实现无法冻结；未知字段测试（load→save→load 等值）无法确定断言对象。

### C-05 `id` 的唯一性范围

- **推荐**：同进程内唯一（打开的两个项目不得同 id）；跨机器不保证全局唯一，也不要求注册中心。
- **替代**：要求全局唯一（UUID 式）并登记到用户级注册表。
- **产品影响**：进程内唯一足够支撑缓存键/锁名；全局唯一会引入注册中心、隐私与清理问题，超出 Phase 2 目标。
- **受影响 Task**：117-A、120、121（重复检测）、未来缓存契约。
- **不裁后果**：`nls-proj-id-duplicate` 的作用域无法定义；缓存键的冲突策略无法定稿。

### C-06 `languageUnits` 在 117-A 阶段是否可出现在项目文件中

- **推荐**：允许（结构占位、元素不透明、原样保留）；117-B 再定义元素语义。
- **替代**：117-A 阶段禁止该字段，等 Task118 冻结后才允许出现。
- **产品影响**：允许占位能让 117-A 的 Schema/示例/读写测试先行，且不阻塞 118；禁止则 117-B 必须整体改 Schema 版本并迁移。
- **受影响 Task**：117-A、117-B、118、121。
- **不裁后果**：Schema 是否含 `languageUnits` 不确定；117-A/117-B 的交付边界与版本号策略无法定稿。

### C-07 项目写锁是否在 117-A 就强制

- **推荐**：强制「写必须持锁」，但锁协议本身单独契约化；117-A 只定义「无锁不写」的语义与 `nls-proj-io-locked` 诊断。
- **替代**：Phase 2 内不做项目锁，仅在 122 迁移时加锁；或先做锁再允许项目写入。
- **产品影响**：先有锁能防 Studio 与 CLI 双写损坏（NLU BL-08 明确要求）；但锁协议（句柄唯一所有权、审计、接管）尚是未批准草案（RV-05-R2），提前强制会绑定未批准协议。
- **受影响 Task**：117-A、121/122、未来锁契约、Studio（T7-1）。
- **不裁后果**：`project.json` 写路径的安全性无法评审；BL-08 的「双写者」要求无法落地；迁移器写入是否安全无法定稿。

## 汇总

| 类别 | 数量 | 状态 |
|---|---|---|
| A 实施者可定 | 12 | 推荐已给出，实现评审确认即可 |
| B 需协调 | 11 | 全部未处理；B-01/B-02/B-03/B-06/B-09 影响冻结或仓库卫生，B-10/B-11 影响命名与排序对齐 |
| C 需 Owner 裁定 | 7 | 全部未裁定；C-01..C-07 均影响本契约冻结或实现范围（C-04 影响写回实现） |

## 变更记录

| 日期 | 变更 |
|---|---|
| 2026-12-07 | 初稿：A 12 项、B 9 项、C 7 项；全部标记 Proposed。 |
| 2026-12-07 | P2-R3 审计修补：契约版本同步 0.2.1；新增 B-10（GameData 所有权/Project 命名与 NLU 冲突）、B-11（排序键与 NLU:359/:365 冲突）；A-10 示例粒度更新为 10 个样本；外部来源统一全路径、来源状态统一指向 PROJECT_MODEL.md §1.3；C 类全部维持未裁定。 |
| 2026-12-07 | P2-R3 修订：契约版本同步 0.2.0；新增来源可复核性声明与 B 表来源状态列；A-10 示例粒度更新为 9 个样本；C-01 补充调用顺序与三形态兼容影响、C-02 补充路径规则引用；C 类全部维持未裁定。 |
