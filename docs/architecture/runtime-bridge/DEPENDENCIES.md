# Runtime Bridge 依赖与接口分析（DEPENDENCIES）

- **状态**：`Draft — Not Reviewed`
- **基线提交**：`8c9aca443d239e6017cd280d48a5ae1dff8bd869`（`8c9aca4`，`origin/main`）
- **日期**：2026-12-07
- **工作流**：P5-T169-PREP（只做调查，不实现）。
- **来源分级**：`[源码实测]` / `[文档声明]` / `[推断]`。凡未标注者，一律按 `[推断]` 处理。
- **读法**：本文的 Task169–180 清单是**候选分解**，不是官方定义；第 0 节说明为什么。

---

## 0. 任务编号来源核验（先读这节，否则会误用本文）

### 0.1 已核验的事实

| 检查 | 结果 |
|---|---|
| 基线 `origin/main` 树内是否有 Task169–180 的定义 | **没有**。全树（源码 + 50 份 docs）grep `Task 169`/`Task169`/`P5-T169`/`Runtime Bridge`/`RuntimeBridge`/`Phase 2 Project Model`/`Phase 3 NTLMOD`/`Phase 4 Runtime` = **0 命中** `[源码实测]` |
| `docs/ROADMAP.md` 是否在 `origin/main` 树内 | **不在**。基线 `docs/` 共 50 个 `.md`，无 `ROADMAP.md`/`ARCHITECTURE.md`/`contracts/`/`design/`；`git log --all -- docs/ROADMAP.md` 只有本地提交 `709e1a3`（2026-12-06）与 `7ec30ef`（2026-12-05），二者均非 `origin/main` 祖先，也未被任何 `refs/remotes/origin/*` 包含 `[源码实测：git for-each-ref --contains]` |
| gitignored 的 `reports/` 是否有 Task169 定义 | **没有**。`reports/`（`.gitignore:107`）108 个文件中 grep `Task\s*169`/`Task169`/`P5-`/`T169` = 0 命中；最近的任务编号物是 `TASK79`–`TASK93` 报告 `[源码实测]` |
| 远端是否有别的分支承载这些定义 | 远端只有 5 个分支：`main`、`review/github-repository-audit`、`review/release-docs`、`review/task79-gh9-generator-safety`、`task/p2-r2-task117-project-model-contract`；无 P5/T169 相关分支 `[源码实测：git ls-remote]` |

**结论**：Task169–180 的官方定义**在当前可访问的仓库与公开远端中不存在**。本文不虚构官方清单。

### 0.2 本文 Task169–180 清单的来源

候选分解由三方材料**推导**，明确标注推导依据：

1. `[文档声明]` `709e1a3:docs/ROADMAP.md` Phase 5 的 T5-1…T5-6（事件信封/会话/进度/状态/客户端/契约测试）——**非 main 树，未获批**；
2. `[文档声明]` `reports/TASK79_ARCHITECTURE_BASELINE_REPORT.md` 关于"Bridge 至少需要六件事"（会话/连接对象、请求关联与超时、事件或状态订阅、错误分类、生命周期与重连）——**gitignored，非公开基线**；
3. `[源码实测]` 本工作流对现有通信面的缺口盘点（见 `EXISTING-STATE.md` §4）。

**编号对应关系**：P5-T169-PREP 的名称表明 169 是 Phase 5 的首个编号；`reports` 中 `TASK79`–`TASK93` 与其后的 `P1_R2_*` 显示，外部任务编号按工作流连续分配（旁证：并行工作流的 `task/p2-r2-task117-project-model-contract` 覆盖 117–135）。因此 169–180 很可能是外部派发编号，仓库内无对应文件。**这一点未经确认，本文不据此断言。**

### 0.3 使用限制

- 不得把本文 §1 的 T169…T180 当作已批准范围、不得据此排期；
- 不得把 §3–§5 的接口字段当作契约；
- 若 Owner 提供官方任务清单，本文 §1 应整体替换，§2–§6 的依赖分析与 Phase 接口仍可复用。

---

## 1. Task169–180 候选分解（12 项，非官方）

> 每项含：候选目标、来源、前置依赖、候选产出、验收线索（用于后续验收设计，不是承诺）、并行性。

### T169 契约骨架与术语（契约先行）

- **目标**：产出协议 v1 草案：事件信封、事件目录、错误分类、版本规则、`session` 语义。**不含实现**。
- **来源**：ROADMAP T5-1；TASK79"六件事"。
- **前置**：无（可立即开始）；但需 Owner 先裁 O-01/O-02 才能定信封的传输无关性。
- **产出**：契约文档 + JSON fixtures 骨架（位置待定，候选 `docs/contracts/RUNTIME_BRIDGE.md`）。
- **验收线索**：每个事件类型/错误类型有 fixture；信封字段无传输细节泄漏。
- **并行**：可与其他所有任务并行（只写文档）。

### T170 会话生命周期与连接管理

- **目标**：session 创建/关闭、心跳、空闲超时、并发策略、关闭时的事件终止语义。
- **来源**：ROADMAP T5-2；TASK79。
- **前置**：T169；O-01（形态）裁定。
- **产出**：会话实现 + 会话级测试（创建/超时/并发/关闭）。
- **验收线索**：空闲超时后资源释放；关闭后无事件泄漏；并发只读会话互不阻塞。
- **并行**：与 T171/T175 并行（不同文件）。

### T171 传输适配与端点隔离

- **目标**：把会话/请求/事件与传输解耦；实现选定传输（O-02）；与既有 24 路由隔离（故障域、线程、全局状态）。
- **来源**：ROADMAP T5-2（"复用现有 loopback listener"）；源码约束 `WebUi.cs:36-39,101-123`。
- **前置**：T170；O-02。
- **产出**：传输层 + 连接关闭语义 + 端口/ACL 失败处理。
- **验收线索**：传输故障不影响 `/api/status`；既有路由冒烟通过。
- **并行**：与 T175 并行；与 T172 串行（同文件 `WebUi.cs` 热点）。

### T172 认证与来源校验

- **目标**：token（候选）、`Origin`/`Host` 校验、写端点白名单、fail-closed、审计不落 token。
- **来源**：`EXISTING-STATE.md` G07（现状 `IsLocal + IsLoopback` 之外无任何校验）；ROADMAP "auth/origin 边界不变或更严"。
- **前置**：T171；O-03。
- **产出**：认证中间层 + 安全测试。
- **验收线索**：无 token 写请求拒绝；伪造 Origin/Host 拒绝；token 不出现在日志与错误体。
- **并行**：与 T173/T174 并行（不同文件）。

### T173 请求关联、超时与取消

- **目标**：request id、deadline、typed timeout、显式取消、终态唯一。
- **来源**：TASK79"请求关联与超时"；现状 `RunBuilderAsync` 无超时。
- **前置**：T169、T170。
- **产出**：请求层 + 取消传播（能取消正在运行的部署）。
- **验收线索**：慢操作超时返回 typed error；取消后不再产生该请求事件；每个请求恰好一个终态。
- **并行**：与 T175 并行。

### T174 部署进度 producer 接入

- **目标**：从 Phase 1 事务侧接收 progress，转为 `deploy.*` 事件；终态与 CLI 结果可对账；同步 REST/CLI 结果不变。
- **来源**：ROADMAP T5-3；`builder/WebUi.cs:719-738`（现状只返回 `{ok,chapter,code}`）。
- **前置**：Phase 1 事务进度源（**外部依赖，见 §7 P-02**）；T173。
- **产出**：producer 适配 + 事件/CLI 对账测试。
- **验收线索**：终态事件字段 == `--json` 输出；取消产生 typed error；`--deploy-state` 可解释最终状态。
- **并行**：独立于 T175（事务 vs 文件）。

### T175 游戏状态与存活归一

- **目标**：读 `state.json`/`state.stamp`/`dr-api.log` 尾部/进程表，发 `game.alive`/`game.state`/`game.log`；每条带 staleness；统一三套存活阈值。
- **来源**：ROADMAP T5-4；源码 `ntl_agent_write_state.gml:3-5`、三处阈值（2.5/3/6 s）。
- **前置**：O-06（是否允许宿主新增只读轮询点）；Phase 4 对文件语义的稳定承诺。
- **产出**：采集器 + staleness + 起落检测。
- **验收线索**：起落各 1 条事件；停止写后 N 秒内标 stale；日志事件与 `dr-api.log` 行一一对应。
- **并行**：与 T171/T173/T174 并行（只读）。

### T176 事件回放与重连

- **目标**：last seq 重连、有界回放窗口、seq 缺口显式报告、去重语义。
- **来源**：ROADMAP T5-6 验收（"客户端中途被杀后按 last seq 重连，漏事件恰好一次"）；TASK79"生命周期与重连"。
- **前置**：T170；O-04/O-05。
- **产出**：窗口存储 + 重连协议 + 缺口报告。
- **验收线索**：窗口内重连漏投 0；窗口外得到 `resync_required`；seq 缺口可观测。
- **并行**：与 T174/T175 并行；是 T177 的前置。

### T177 背压与慢消费者

- **目标**：有界队列、drop-and-resync、慢消费者不拖死生产者；不引入阻塞式 backpressure。
- **来源**：ROADMAP 风险段（"慢消费者拖死部署"）；`EXISTING-STATE.md` G08。
- **前置**：T176。
- **产出**：队列策略 + 慢消费者测试。
- **验收线索**：注入慢消费者后部署时限不变；客户端按 `resync_required` 恢复一致。
- **并行**：与 T178 并行（不同文件），与 T176 串行。

### T178 客户端与 JSONL 输出

- **目标**：`--bridge-events`（或等价）把事件流写 stdout 为 JSONL；人类输出走 stderr；提供 PowerShell/Python 最小可重连客户端示例。
- **来源**：ROADMAP T5-5；现状 `--json` 白名单 20 个命令、纯 JSON 9 个。
- **前置**：T170、T174、T175、T176。
- **产出**：CLI 入口 + 两种语言示例 + 输出流纯净性测试。
- **验收线索**：外部脚本只消费 stdout 跟完一次部署；stdout 无非 JSON 行；示例可在无 GUI 环境跑通。
- **并行**：T179 可与之并行开发（测试先行）。

### T179 契约测试与 fixtures

- **目标**：seq 单调、schema 校验、replay 窗口、重连、慢消费者、错误映射、既有路由回归、事件/CLI 对账；测试可离线跑（无游戏、无网络）。
- **来源**：ROADMAP T5-6；现有测试范式为"结论行 + fail-closed 正则"（`tools/selftest-gate.ps1`）。
- **前置**：T169；各实现任务的测试钩子。
- **产出**：`tools/bridge-test.ps1`（候选路径）+ fixtures + 离线模式。
- **验收线索**：坏请求返回 typed error 不 500；既有路由冒烟前后一致；seq 断言在 1000 条随机事件下稳定。
- **并行**：与 T171–T178 并行（契约先行，测试可先红后绿）。

### T180 文档与迁移说明

- **目标**：契约文档定稿（若获批）、`docs/WEBUI.md` 路由数差异修正（22 vs 24）、双轨共存/弃用时间表、故障排查。
- **来源**：ROADMAP 交付物（"更新 docs/WEBUI.md"）；`EXISTING-STATE.md` §7.1 的 6 处文档矛盾。
- **前置**：T169、T171、T178。
- **产出**：文档 + 迁移说明。
- **验收线索**：文档声明与源码逐条可核对；无"文档虚构命令/端点"类残留。
- **并行**：最后执行（依赖面最广）。

---

## 2. 候选依赖图

### 2.1 DAG

```text
T169 ──┬─> T170 ──┬─> T171 ──> T172
       │          ├─> T176 ──> T177
       │          └─> T173 ──> T174 ──┐
       │                            │
       ├─> T175 ──────────────────── ┤
       │                            ├─> T178 ──> T180
       └─> T179 <───────────────────┘
```

### 2.2 关键路径

`T169 → T170 → T173 → T174 → T178 → T180`（契约 → 会话 → 请求层 → 事务接入 → 客户端 → 文档）。

**关键路径上的外部阻塞点**：T174 依赖 Phase 1 事务进度源（§7 P-02）。若该前置不满足，关键路径断裂，建议 Owner 选择：(a) 等 Phase 1；(b) 允许 Bridge 从日志/阶段文本推导 progress（`[推断]` 可行，但精度低、易与事务漂移）；(c) 首版只做"开始/结束"两态进度。

### 2.3 阻塞边与理由

| 边 | 为什么必须串行 |
|---|---|
| T169 → 全部 | 信封与错误分类是公共依赖，先改会返工所有人 |
| T170 → T171 | 传输承载会话；先有 session 才有连接生命周期 |
| T170 → T173 | 请求 id 需要会话作用域 |
| T171 → T172 | 认证挂在传输中间层 |
| T173 → T174 | 取消/超时语义决定进度事件如何终止 |
| T176 → T177 | 有界队列的丢弃策略依赖回放窗口定义 |
| T174,T175,T176 → T178 | 客户端消费的是这三类事件的并集 |
| 全部 → T180 | 文档要按最终实现写 |

### 2.4 依赖失败模式

| 前置失败 | 后果 | 缓解候选 |
|---|---|---|
| Phase 1 无 progress | T174 精度退化为两态 | 见 §2.2 选项 (b)(c) |
| Phase 4 改 `state.json` 结构 | T175 事件字段失真 | T175 的事件 schema 自带 `stateSchema` 嗅探 + 未知字段透传 `[推断]` |
| Owner 不裁传输 | T171 无法开工，但 T169/T175/T179 可先做 | 先做传输无关部分 |
| 认证方案被否 | T172 重做；写操作上线受阻 | 首版只读 + 本地文件触发，暂不开写端点 |

---

## 3. 与 Phase 2（Project Model）的接口关系

### 3.1 现状与缺口

- `[源码实测]` 当前"项目/章节"的判定散落在 `builder/Paths.cs`（game root 探测、`chapters/` 索引）、`index/ch*.json`（轻量索引）、`builder/Chapters.cs`；**没有统一的 project id**。
- `[文档声明]` ROADMAP 把 Phase 2 定义为"统一项目模型 + NLS 三语言只读前端"，并明确 **NTLMOD 不在 Phase 2**（见 `reports/ROADMAP_CONSISTENCY_REVIEW_2026-12-05.md` 记录的冲突项）。但当前 `origin/main` 上**没有** Project Model 的实现或契约。

### 3.2 Bridge 需要 Phase 2 提供什么（候选）

| 需求 | 用途 | 若缺失的替代 |
|---|---|---|
| 稳定的 `projectId`（或 root+chapter 归一标识） | 事件载荷里标识"这是哪个项目的部署进度/状态" | 复用现有 chapter 名 + game root 摘要 `[推断]` |
| 章节枚举的单一来源 | `deploy.started` 的 target 字段可校验 | 直接调用 `Chapters.List()` `[源码实测存在]` |
| 项目根的可写性/位置语义 | 决定日志/事件落点 | 沿用 `Paths` + `GamePaths` 双根表 |

### 3.3 Bridge 不应依赖什么

- **不解析 NLS/内容**：事件载荷只透传标识，不做语义解释；
- **不复刻 game root 探测**：必须调用现有 `Paths.DetectGameRoot`/`GamePaths.InstallDir`（`builder/Paths.cs:38-67`、`builder/GamePaths.cs:31-96`），否则两套探测会漂移 `[推断]`；
- **不把 project 快照塞进事件**：快照可能很大，且会让事件流变成第二事实源。

### 3.4 需要 Phase 2 Owner 确认

1. project id 是否会在 Phase 2 引入？字段名与稳定性？`（O-07）`
2. 章节/项目根判定是否会被 Phase 2 重写？若是，Bridge 的适配点在哪一层？

---

## 4. 与 Phase 3（NTLMOD）的接口关系

### 4.1 现状与缺口

- `[源码实测]` 当前 mod 是**目录 + `mod.json`**（`builder/ModManifest.cs`、`live/*/mod.json`），有 `mods`/`mod-saves` 目录；部署以"把 mod 文件合并进 `data.win`"为主（`builder/Injector.cs`），**没有容器格式**，也没有"每 mod 事务"与"单一 owner"概念。
- `[文档声明]` ROADMAP Phase 3 定义 "NTLMOD 容器 + 每 mod 事务 + mod 工作区单一 owner"；这四个术语在 `origin/main` 中 0 命中。

### 4.2 Bridge 需要 Phase 3 提供什么（候选）

| 需求 | 用途 | 说明 |
|---|---|---|
| 容器/包标识（`containerId`、版本、校验结果） | 错误载荷与 `container.verify` 事件 | 现状错误只有中文文本 |
| 事务边界（开始/提交/回滚） | 与 T174 的 progress 对齐；回滚产生 `deploy.failed` 的 `detail` | Phase 3 拥有事务，Bridge 只订阅 |
| mod 工作区 owner 规则 | 避免 Bridge 或 GUI 直接写 mod 目录造成竞态 | 现状 `ModWorkspaceGuard` 只防安装期冲突 `[源码实测]` |

### 4.3 硬边界

- **单写者规则**：Bridge **不得**直接写 mod 工作区；所有写操作经 Phase 3 授权路径。这既保护容器一致性，也避免与 `--watch-external` 的 junction 修复冲突（`builder/Program.cs:1497-1523`）。
- **Bridge 不开容器**：不得为了事件载荷去读容器内部；只接收 Phase 3 已解析的身份。
- **错误归属**：容器校验失败必须由 Phase 3 定义错误码，Bridge 只做映射（不得自定义语义）。

### 4.4 需要 Phase 3 Owner 确认

1. 容器身份在事件里以什么粒度出现（mod / pack / 容器）？`（O-08）`
2. 事务回滚是否产生进度事件（还是只有终态）？
3. `mods/` 与 `mod-saves/` 的根是否会被 Phase 3 改变？（会影响 T175 的日志 tail 与 `live/` 根）

---

## 5. 与 Phase 4（Runtime）的接口关系

### 5.1 现状与缺口

- `[源码实测]` 游戏侧 API 版本有**三个字符串**：`builder/Paths.cs:114 ApiVersion() => "1.1.1"`（注入进 `data.win` 的兼容层版本）、`api/scr_ntl_init.gml:13 global.ntl_version = "1.1.0"`、`:14 global.ntl_live_api = "1.2.0"`。三者语义不同且无交叉校验。
- `[源码实测]` `api/ntl_api_version_check.gml:8-12` 只比较 **mod 声明**的主版本号，不匹配仅告警、**不阻断加载**（`:14`）。
- `[源码实测]` 游戏侧状态产物无版本字段：`state.json` 字段见 `ntl_agent_state.gml`（`frame/boot/scope/room/.../flags`），无 `schema`/`version`；`state.stamp` 只在写成功后更新（`ntl_agent_write_state.gml:5`）。
- `[文档声明]` ROADMAP Phase 4 为 "运行时 API 版本 + 注入门 + 隔离 + 兼容矩阵"；未实现。

### 5.2 Bridge 需要 Phase 4 提供什么（候选）

| 需求 | 用途 | 若缺失的替代 |
|---|---|---|
| 唯一权威的 API/协议版本号 | `session.welcome` 的能力声明、`unsupported_version` 判定 | Bridge 自建协议版本（与游戏 API 版本解耦）`[推断]` |
| 游戏状态文件的稳定性承诺（路径、频率、字段、stamp 语义） | T175 的事件 schema 与 staleness | 嗅探 + 未知字段透传；字段缺失降级为 `null` |
| typed runtime error（如注入失败、版本不匹配） | `deploy.failed` 的 `code` | 从 `dr-api.log` 文本匹配（脆弱）`[推断]` |
| 隔离/注入门的失败语义 | 部署前预检事件 | 沿用现有 `--validate-kristal`/doctor 输出 |

### 5.3 硬边界（与 `BOUNDARIES.md` C-1/C-2 一致）

- **Bridge 不得新增/修改 `api/*.gml`**：游戏侧协议由 Phase 4 拥有；Bridge 只是**只读消费者**。
- **Bridge 不得要求游戏主动连接**：`api/` 全量 grep 无 socket/HTTP/管道/启动进程；`execute_program`/`url_open` 仅存在于注释中（`ntl_ext_launch.gml:6-7`）。因此事件流的"游戏状态"必须是宿主侧轮询派生。
- **Bridge 不得写 agent 目录**：agent 通道（`inbox.txt`/`mode.flag`）是**控制**通道且有独占语义（`ntl_agent_tick.gml:40-48`）；Bridge 若写它会与 `tools/agentctl.py` 抢锁。若要暴露"游戏控制"，应作为单独的、显式的适配器，并在契约里声明与 agent 协议的关系（O-09）。

### 5.4 需要 Phase 4 Owner 确认

1. `state.json` 是否会在 Phase 4 加版本字段？频率与字段稳定性承诺？
2. 三个版本字符串（1.1.1 / 1.1.0 / 1.2.0）哪个是"运行时协议"权威？`（O-10）`
3. Phase 4 是否计划把 `agent` 通道纳入其 API 面？（若是，Bridge 的游戏状态来源会变）

---

## 6. 与其余阶段/组件的接口

| 对象 | 关系 | 接口候选 | 风险 |
|---|---|---|---|
| Phase 1（部署事务/缓存/基线） | Bridge 的 progress 源与对账基准 | 事务对象发 `progress(phase,target,step,percent)`；终态 == CLI `--json` | 进度与真实事务漂移；`baseline.json` 唯一真相被事件流稀释 |
| Phase 5 本身（本文范围） | 会话/事件平面 | 见 §1 | 范围蔓延到 NAR（Phase 6） |
| Phase 6（NAR） | 未来消费者 | 事件信封需能承载 `toolCallId`/`changesetId`（现在不实现，只预留不冲突） | 若 v1 信封封闭，NAR 需 v2 |
| Phase 7（Studio） | 消费者 | 只读订阅 + 诊断显示 | Studio 直接读文件会绕过 staleness |
| `--watch-external` 守候进程 | 共享游戏文件与 junction 修复 | 事件化其状态（可选） | 与 T175 重复读文件；单实例互斥（`NTL_WATCH_EXTERNAL`）`[源码实测]` |
| Web UI（24 路由） | 复用/并列 | 见 `BOUNDARIES.md` §6 | 同步 handler 与事件流共享进程；`CaptureConsole` 是进程级 `Console.SetOut` 锁 |
| 插件宿主 | 进程内 ABI | 可作为事件源（可选） | 无沙箱，不能当安全边界 |
| `tools/agentctl.py` + agent 协议 | 相邻但不同 | 不并入；最多作为"游戏控制"的显式适配器 | 独占语义/无认证；写它等于抢锁 |

---

## 7. 前置条件清单

### 7.1 必须存在（缺则阻塞）

| 编号 | 前置 | 现状 | 阻塞谁 |
|---|---|---|---|
| P-01 | 一个可复用的本地监听面（或明确的替代传输） | 存在 `WebUi` 24 路由，loopback-only（`WebUi.cs:101-123`） | T171 |
| P-02 | 部署事务能发进度（或 Owner 批准降级方案） | **不存在**（`/api/deploy` 只有终态） | T174 |
| P-03 | 游戏状态文件语义稳定（路径/频率/stamp） | 存在但无版本承诺（`ntl_agent_write_state.gml:3-5`） | T175 |
| P-04 | 错误分类与部署/容器 Owner 达成一致 | 不存在（中文文本 + 退出码） | T169/T174 |
| P-05 | 可离线跑的测试入口（无游戏） | 部分存在：`--self-test`、`test.bat`、`tools/selftest-gate.ps1` | T179 |
| P-06 | "事件流不是事实源"被写成约束 | 不存在（本文提出） | T174/T178 |

### 7.2 应当存在（缺则降级）

| 编号 | 前置 | 现状 | 降级方案 |
|---|---|---|---|
| P-07 | `docs/WEBUI.md` 与代码一致（22 vs 24 路由） | 不一致 | 契约文档不复述路由数，引用源码 |
| P-08 | `docs/AGENT_PROTOCOL.md` 6 处矛盾修正 | 未修正 | Bridge 不复述 agent 协议 |
| P-09 | 写域协调（`WebUi.cs`/`Program.cs` 热点） | 无协调机制 | 任务串行 + 小步提交 |
| P-10 | Windows-only 假设写入文档 | 未写（大量 Win32） | 在契约里显式声明 |

---

## 8. 并行建议

### 8.1 并行组

| 组 | 任务 | 写域（候选） | 并行安全性 |
|---|---|---|---|
| A 契约先行 | T169 + T179 骨架 | `docs/`、`tools/bridge-test.ps1` | 高（不碰生产代码） |
| B 状态采集 | T175 | 新文件（如 `builder/Bridge/GameFeed.cs`）、`gui/` 只读 | 高（只读文件；与 A/C 无交集） |
| C 传输与安全 | T171 → T172 | `builder/WebUi.cs`（或新文件）、认证中间层 | 中：两者同文件，必须串行 |
| D 事务进度 | T173 → T174 | `builder/Program.cs` deploy 路径、新 bridge 文件 | 低：`Program.cs` 是全仓热点，必须与 T178 串行 |

### 8.2 建议的首批并行（3 条线）

1. **线 1**：T169（契约）→ T179（测试骨架）；
2. **线 2**：T175（游戏状态，只读，与契约无关的部分可先用临时结构）；
3. **线 3**：T170（会话）→ T171（传输）→ T172（认证）。

三条线的写入文件基本不相交。**T173/T174/T178 应后置**，因为都落在 `builder/Program.cs` 或部署路径上，需要先定契约与请求语义。

### 8.3 不建议并行的情况

- T174 与 T178 同时改 `Program.cs`（合并冲突 + 语义耦合）；
- T171 与 T172 同时改 `WebUi.cs`；
- T175 与"守候进程事件化"同时改游戏文件读取口径（会引入第三种 staleness 阈值）。

---

## 9. 风险登记（候选）

| 编号 | 风险 | 触发条件 | 影响 | 缓解候选 |
|---|---|---|---|---|
| R-01 | 任务编号错配 | 本文候选 ≠ 官方 169–180 | 排期/范围错位 | 拿到官方清单即替换 §1 |
| R-02 | 进度漂移 | 进度由日志文本推导而非事务对象 | 事件与最终状态矛盾 | 终态必须来自事务对象；事件带 `source` 字段 |
| R-03 | 第二事实源 | 客户端只读事件不查 CLI | 状态不一致、难以排查 | 事件带采集时间；文档写明"以 CLI/文件为准" |
| R-04 | 慢消费者拖死部署 | 无界队列/阻塞写 | 部署超时 | T177 有界 + drop-and-resync |
| R-05 | 认证缺失导致本机任意程序可写 | 直接暴露写端点 | 本机任意程序可触发部署/关机 | T172；首版只读 |
| R-06 | 与既有工具链冲突 | 改 `--json`/退出码/路由 | `test.ps1`/`verify-fast.ps1` 红 | T180 双轨规则；只增不改 |
| R-07 | Windows 专属假设被忽略 | 跨平台承诺 | 无法交付 | 显式声明 Windows-only |
| R-08 | `state.json` 半截读 | 非原子覆盖 + 客户端无重试 | 事件载荷解析失败 | 读取端 try/parse 重试 + staleness |
| R-09 | agent 通道被误当 Bridge | 文档/命名混淆 | 安全面被低估 | 术语表 + `BOUNDARIES.md` §1.2 |
| R-10 | 进度事件与 `launch-request.json` 语义重叠 | 两者都描述"部署开始" | 双写不一致 | 明确 launch-request 是游戏退出触发器，不是部署状态 |

---

## 10. 候选验收门（供 Owner 裁剪）

| 门 | 条件 | 对应 |
|---|---|---|
| G1 契约冻结 | 信封/错误/版本规则评审通过，fixtures 齐 | T169/T179 |
| G2 只读可用 | 外部脚本能跟完一次部署且只读事件 | T174/T178 |
| G3 重连可用 | 杀客户端后按 last seq 重连，漏投符合裁定语义 | T176 |
| G4 安全可用 | 未认证写请求被拒；Origin/Host 校验生效 | T172 |
| G5 不回归 | 既有 24 路由、`--json`、退出码、`test.ps1` 全绿 | T180 |
| G6 无第二事实源 | 删除事件层不改变任何部署结论 | 全局 |

---

## 11. 尚需 Owner 裁定的架构方向

> 这些是**决策**，不是本文能定的。每条给出选项与影响，建议按编号顺序裁定（前面的决定后面的）。

| 编号 | 问题 | 候选选项 | 影响 |
|---|---|---|---|
| O-01 | Bridge 的进程形态 | (a) 独立 `--bridge` 进程；(b) 寄宿 `WebUi`；(c) 扩展 `--watch-external` | 决定写域、生命周期、故障隔离、认证位置 |
| O-02 | 传输 | (a) 复用现有 loopback listener；(b) 新 loopback 端口；(c) 命名管道；(d) 文件队列；(e) 增强 stdio | 决定 T171 全部工作与安全面；与 ROADMAP"不开新端口"倾向冲突需明确 |
| O-03 | 认证策略 | (a) 读写都要求 token；(b) 只写要求；(c) 只读免认证+写 token | 决定能否"浏览器直接看进度"；决定 T172 范围 |
| O-04 | 投递语义 | (a) 至少一次 + 客户端去重；(b) 恰好一次（需持久化） | (b) 违反"观察者"约束；影响 T176/T177 |
| O-05 | 回放窗口 | (a) 固定条数（如 1000）；(b) 固定时长（如 60 s） | 内存/慢消费者/诊断体验 |
| O-06 | 游戏状态采集点 | (a) 允许宿主新增只读轮询；(b) 复用守候进程已有轮询；(c) 不新增（只能被动查询） | 决定 T175 成本与 Phase 4 边界 |
| O-07 | Project id | (a) 等 Phase 2 引入；(b) Bridge 自造 `root+chapter` 摘要 | 事件载荷稳定性 |
| O-08 | 容器身份粒度 | (a) 容器级；(b) mod 级；(c) pack 级 | 错误载荷与 `container.verify` 事件设计 |
| O-09 | 与 agent 协议的关系 | (a) 完全隔离；(b) 只读消费状态；(c) 提供显式"游戏控制"适配器 | 安全面与独占语义 |
| O-10 | 版本权威 | (a) `Paths.ApiVersion`(1.1.1)；(b) `ntl_version`(1.1.0)；(c) 新建协议版本与游戏 API 版本解耦 | 版本兼容矩阵 |
| O-11 | 事件流寿命 | (a) 长于事务（保留历史）；(b) 随事务结束 | 与"不活得比事务久"（ROADMAP 退出标准）冲突需明确 |
| O-12 | 语言/平台承诺 | (a) Windows-only；(b) 跨平台（需替换 Win32） | 交付面与测试矩阵 |
| O-13 | 兼容期长度 | (a) 只增不改、无限期双轨；(b) 定义弃用时间表 | 维护成本 |
| O-14 | 是否允许 Bridge 触发"取消部署" | (a) 允许（需事务支持回滚）；(b) 首版不允许，仅超时 | 决定 T173 的取消语义是否真能落地 |

---

## 12. 本文的核实边界

- **已核实**：现有通信机制清单、机制缺席、版本字符串、文档矛盾、外部任务编号缺口、Phase 2/3/4 在 `origin/main` 中的实现状态（= 未实现）。
- **未核实（不可作为事实）**：Task169–180 官方定义、ROADMAP 是否会被采纳、Phase 2/3/4 的最终接口字段、Owner 的任何决策。
- **不可推断**：不得从本文推出"Bridge 已获批"、"协议已冻结"、"T169 即 Task169 实现"。