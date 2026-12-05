# GitHub 仓库审计报告（Task79-GH）

| 项目 | 内容 |
|---|---|
| 审计对象 | `doge-e/Neutraled`（DELTARUNE runtime mod framework） |
| 审计日期 | 2026-12-05（Asia/Shanghai） |
| 审计性质 | 只读审计 + 脱敏报告推送（不修改仓库设置、不推送 main、不改写历史） |
| 审计执行 | AI 编码代理（本地只读采集 + GitHub 匿名只读 API） |
| 本报告位置 | `docs/reviews/GITHUB_REPOSITORY_AUDIT.md`（审查分支 `review/github-repository-audit`） |

## 0. 脱敏声明与审计方法

- 本报告不含 GitHub 凭据、SSH 私钥、Token、Cookie、密码或任何认证材料；认证结论只写"可用/不可用"与机制类型。
- 本报告不含本机用户目录绝对路径、内网地址与私人工具目录名；涉及处统一以下列占位符表示：
  - `<user-home>`：本机用户目录
  - `<steam-library>`：Steam 库目录
  - `<local-tool-dir>`：本地私有工具目录
- 审计证据来自：`git` 只读命令（`status`/`log`/`ls-remote`/`rev-list`/`ls-files`/`for-each-ref`）、GitHub REST API 匿名只读请求、对已跟踪与未跟踪文件的文本扫描。
- 涉及密钥/路径的扫描仅统计命中数量与文件分布，不在报告中复述命中内容。

## 1. 审计时点与仓库同步状态

### 1.1 本地仓库

| 项 | 值 |
|---|---|
| 仓库根 | 位于 Steam 库内游戏目录下的 `Neutraled` 子目录 |
| 分支 | `main` |
| HEAD | `80ebf173f2dc5ad4ca22704ef98c012bf3404c07`（`Task 78: expose light battle data and script API`） |
| 远端 | `git@github.com:doge-e/Neutraled.git`（SSH） |
| 远端默认分支 | `main` |
| `origin/main` | `8c9aca443d239e6017cd280d48a5ae1dff8bd869`（`fix(builder): say which chapters a batch restore could not bring back (task 55)`） |
| ahead / behind | `ahead 22` / `behind 0`（`git rev-list --left-right --count origin/main...HEAD` = `0 22`） |
| 合并基点 | `8c9aca4`（即远端 main 当前提交） |
| 本地提交总数 / 远端 main 提交总数 | 194 / 172 |
| 未跟踪文件 | 28 项，无已修改、无已暂存 |

### 1.2 未推送提交范围（22 个提交）

- 22 个提交、41 个文件、`+14,172 / -42`，全部为 `.cs` / `.md` 源码与 `sdk/Neutraled.PluginSdk/Contract.cs`，无二进制文件。
- 内容集中在 Creator Studio / map editor / light battle 运行模板等 Task 56–78 的工作，例如：
  - `mapedit/src/ntl-mapedit/AssetLayerReferences.cs`
  - `mapedit/src/ntl-mapedit/DialogueIr.cs`（455 行）
  - `mapedit/src/ntl-mapedit/LightBattleRuntimeTemplates.cs`（1239 行）
  - `mapedit/src/ntl-mapedit/MapeditSelfTest.cs`（+2885）
  - `mapedit/src/ntl-mapedit/StudioWorkspaceForm.cs`（951）
  - `docs/creator-studio-core-project-spec.md`
  - `builder/PluginHost.cs`
- 对该 diff 做敏感信息扫描（凭据、私钥、Token 赋值、本机路径、用户目录）：**0 命中**。

### 1.3 工作区未跟踪内容

| 路径 | 大小 | 性质 |
|---|---|---|
| `docs/REVIEW_BUNDLE_CACHE_FP.md` | 34,448 B | 本地评审笔记，含本机路径 |
| `index/entities.json` | 4,976,971 B | 生成物/索引缓存，未纳入 `.gitignore` |
| `reports/`（26 个 `.md`） | 最大 49,471 B | 本地执行报告，多份含本机路径、内网地址 |

结论：工作区本身干净（无未提交修改），但上述三类内容长期以未跟踪状态存在，既污染 `git status`，也是误提交的高风险来源。

## 2. 仓库可见性与认证状态

### 2.1 可见性（匿名 API 可读，已证实）

| 项 | 值 |
|---|---|
| 仓库 | `doge-e/Neutraled` |
| 可见性 | **public** |
| 创建时间 | 2026-09-28 |
| 最近推送 | 2026-12-04T09:04:39Z（即远端 main 的 `8c9aca4`） |
| 默认分支 | `main` |
| 体积 | 约 12.4 MB（API 口径），本地工作树 972 个跟踪文件 / 27.5 MB |
| 许可证 | MIT（`LICENSE`）；`NOTICE` 说明字体派生页面与第三方二进制引用的许可边界 |
| 标签 | 7 个：`v1.0.0`、`v1.0.1`、`v1.0.3`…`v1.0.7` |
| Releases / 开放 PR / 开放 Issue | 0 / 0 / 0 |
| 分支保护 | 未启用（`protected=false`） |
| 协作功能 | Projects 开启，Discussions 关闭，topics 为空 |
| GitHub Actions | 无任何 workflow（`actions/workflows` 返回空列表）；`actions/permissions` 匿名不可读（HTTP 401） |

### 2.2 认证状态

| 项 | 结论 |
|---|---|
| 推送通道 | SSH（`git@github.com`），`ssh -T` 返回 `Hi doge-e! You've successfully authenticated` |
| `gh` CLI | 未安装 |
| 凭据管理器（GCM）/ credential helper | 未配置 |
| 全局 `~/.gitconfig` | 不存在；仓库本地身份为 `Neutraled Dev <neutraled@localhost>` |
| 环境变量中的 GitHub Token | 未发现（`GH_TOKEN`/`GITHUB_TOKEN` 均未设置） |
| 明文凭据 | 全历史扫描 0 命中（见 §3 与附录 B） |

含义：当前推送依赖本机 SSH 私钥，属于"工作可用但环境不可复现"的状态；换机或换协作人时没有文档化流程。

## 3. 仓库管理现状与问题清单

### 3.1 现状摘要

- 单人项目的"线性直推"模式：全部 194 个提交都在 `main` 上，远端 main 为纯 fast-forward 历史；2026-12-04 曾一次性直推 41 个提交到 main。
- 提交信息整体质量较好：**88.1%（171/194）** 符合 Conventional Commits 前缀；但 **23 条**为 `Task NN: ...` 大写格式，与前者混用；只有 **26.3%** 的提交消息显式包含任务编号。
- 仓库文档丰富但入口单一：README 136 行覆盖构建、快速开始、兼容性规则、已知限制；`docs/` 下有 48 个 Markdown；但缺少 `CONTRIBUTING`、`SECURITY`、PR/Issue 模板与 `CODEOWNERS`，也没有 `.github/` 目录。
- 质量门禁完全在本地：仓库根有 `test.ps1`/`test.bat`、`_test/`（含自动截图测试脚本）、`kristal-validation/` 等，但没有 CI 配置，门禁结果只存在于本地日志与报告里。
- 公开仓库中已存在本机路径痕迹：远端 main 的已跟踪文件中命中 **54 处**本机用户目录路径，分布在 **22 个文件**（多为 `docs/` 下的评审/审计文档与 `agentmode/traverse/` 下的脚本）；全历史累计 **163 处**。未发现任何凭据类泄漏。
- 仓库体积有优化空间：`index/ch1..ch5.json` 合计约 12 MB（自述为"仅键名、无正文"的轻量索引）；`agentmode/traverse/data/*.jsonl` 有 17 个、含运行时遍历日志；另有 640 KB 级字体 PNG。

### 3.2 问题清单（P0–P3）

优先级定义：**P0** 凭据/隐私/游戏资源的即时泄漏风险；**P1** 显著危及仓库可信度或安全基线，应在本周期内处理；**P2** 影响可维护性与协作效率，建议排期；**P3** 改进项。

| # | 级别 | 问题 | 证据 | 影响 | 建议 |
|---|---|---|---|---|---|
| 1 | **P1** | 公开仓库已跟踪文件中含本机用户目录绝对路径 | 远端 main 树命中 54 处 / 22 文件；全历史 163 处 | 对外披露本机账户名、目录结构与内部工作流；虽非凭据，但属可避免的隐私暴露 | 后续新提交禁止写入本机绝对路径；评审文档入库前跑脱敏检查；历史记录不重写（强推被明令禁止），在 CONTRIBUTING/SECURITY 中声明该边界 |
| 2 | **P1** | `reports/` 未纳入 `.gitignore`，且多份报告含本机路径与内网地址 | `reports/` 26 个未跟踪文件；其中多份命中 `<user-home>`/内网地址 | 一次 `git add -A` 即把隐私与内部信息推到公开仓库 | `.gitignore` 增加 `reports/`；报告默认只留本地；只允许经脱敏的评审文档进入 `docs/reviews/` |
| 3 | **P1** | `main` 无分支保护，且历史为直推模式 | `protected=false`；2026-12-04 一次直推 41 个提交 | 任何持有写权限的会话都可直接改写 main；无审查、无 CI 门禁兜底；出错只能靠强推或补提交 | 开启 main 分支保护（至少要求 PR + 状态检查）；开发改走任务分支 |
| 4 | **P1** | 本地 22 个提交（Task 56–78）与远端脱节，远端没有对应源码 | `ahead 22`；远端 main 停在 task 55 | 外部审查者（含 ChatGPT）无法从远端核对最新实现；分叉越久合并成本越高 | 先报告源码范围与风险，经用户确认后按任务分支推送；不要一次性改写 main 历史 |
| 5 | **P2** | 无任何 CI / 质量门禁 | 无 `.github/workflows`；`test.ps1` 仅在本地运行 | 构建与自测结果不可复核；回归只能靠人工执行 | 增加最小 CI（构建 + 可在无游戏本体环境运行的自测）；游戏内实机测试保持本地手工 |
| 6 | **P2** | 提交规范双轨制，任务可追溯性弱 | 23/194 为 `Task NN:` 大写格式；26.3% 含任务号 | 按任务回溯变更需要人工读 diff；自动生成 changelog 困难 | 统一 Conventional Commits；固定 footer（如 `Task: 78`）；任务提交边界保持单一职责 |
| 7 | **P2** | 运行时/派生大文件入库 | `index/ch*.json` 约 12 MB；`agentmode/traverse/data/*.jsonl` 17 个含运行时日志 | 仓库膨胀、diff 噪声；运行时日志可能含环境相关字段 | 评估是否改为按需生成/发布附带；日志类文件移出跟踪；如需保留则压缩并说明来源 |
| 8 | **P2** | 协作与安全文档缺失 | 无 `CONTRIBUTING`、`SECURITY`、`CODEOWNERS`、PR/Issue 模板 | 第三方无法判断如何提交、如何报告漏洞、哪些目录受保护 | 补齐最小三件套：CONTRIBUTING（分支/提交/报告规则）、SECURITY（漏洞报告渠道与不公开项）、PR 模板（清单：脱敏/构建/自测） |
| 9 | **P3** | 版本号与 Tag 不一致 | Tag 至 `v1.0.7`（2026-10-03）；README changelog 已到 1.2.1 | 发布物与 Git 历史对不上，无法按 Tag 复现版本 | 确定版本号唯一来源（建议 README/程序集/Tag 同步）；补 `v1.2.x` Tag 需用户决策 |
| 10 | **P3** | 提交身份为占位邮箱、无全局 Git 配置 | 仓库本地 `neutraled@localhost`；无 `~/.gitconfig` | 贡献归属不可验证；换机后环境不可复现 | 文档化开发环境（Git 身份、SSH、.NET 9/UTMT 依赖）；个人邮箱可继续用占位以保护隐私，但需在 CONTRIBUTING 说明 |
| 11 | **P3** | `.gitattributes` 为 `* -text` | 仓库根 `.gitattributes` | 禁用自动换行规范化，跨平台协作可能出现行尾差异 | 保持现状可接受（Windows 单平台）；若引入跨平台 CI 再评估 |
| 12 | **P3** | topics 为空、无发布说明 | API `topics=[]`；Releases 0 | 可发现性与发布可追溯性弱 | 补 topics；需要分发时再引入 Release，不在本任务范围 |

### 3.3 已证实 vs 待确认

**已证实**：#1–#12 中除 #3 的"保护规则细节"、#7 的"版权边界"外，均由命令/API/文件扫描直接证实。

**待确认**：

- 分支保护的完整规则（required checks、强制 PR、管理员豁免）需仓库管理员在设置页或带认证的 API 查看（匿名 `branches/main/protection` 返回 401）。
- Actions 的仓库级权限（允许哪些 Action、是否允许 fork PR 触发）同样需认证后查看（匿名 401）。
- `index/ch*.json` 与 `agentmode/traverse/data/*.jsonl` 是否触及第三方游戏数据的再分发边界，需项目所有者判断；本报告只提出体积与合规复核建议，不代替法律判断。
- 远端是否配置了 deploy key / 组织策略限制，无法从本机状态推断。

## 4. 推荐策略

### 4.1 分支模型（单人项目的最小可用版）

| 分支 | 用途 | 规则 |
|---|---|---|
| `main` | 稳定线，只接受经审查的合并 | 分支保护：禁止直推、要求 PR、要求 CI 通过 |
| `task/<NN>-<slug>` | 单个任务的开发分支（如 `task/79-gh-audit`） | 从 `main` 切出；一个任务一个分支；完成后 PR |
| `review/<slug>` | 只放评审/审计文档的分支（如本次 `review/github-repository-audit`） | 只含文档，禁止夹带源码；可随时删除 |
| `fix/<slug>` | 线上问题热修 | 从 `main` 切出，快速 PR |
| `release/v<major>.<minor>`（可选） | 需要冻结版本时使用 | 仅在准备发布时创建 |

要点：**禁止直推 main**；任务分支与报告分支分离；分支名小写、连字符分隔。

### 4.2 提交规范

- 统一 Conventional Commits：`feat|fix|docs|test|refactor|build|chore(scope): summary`。
- 任务号放 footer 而非标题前缀，便于同时满足规范和追溯：

```text
feat(lightbattle): expose runtime template data

Task: 78
```

- 一个提交只做一件事；"代码 + 临时日志 + 报告"不得混入同一提交。
- 提交前检查：`git status` 只含预期文件、`git diff --check`、敏感信息扫描通过。

### 4.3 报告与文档管理

| 类型 | 存放位置 | 是否入库 | 说明 |
|---|---|---|---|
| 本地执行报告（含路径/日志/命令回执） | `reports/`（本地） | **否**，加入 `.gitignore` | 默认只留本地，便于复盘 |
| 脱敏评审/审计报告 | `docs/reviews/` | 是（经检查后） | 面向外部读者的结论性文档 |
| 设计与协议文档 | `docs/` | 是 | 现状已有 48 篇，建议在 README / `docs/README.md` 建索引 |
| 构建产物、缓存、索引缓存 | 由 `.gitignore` 排除 | 否 | 如 `index/entities.json`、本地 config/state |

脱敏检查至少覆盖：本机用户目录、`AppData`、Steam 库路径、内网/回环地址、私有工具目录名、Token/密钥模式（`ghp_`、`AKIA`、`sk-`、私钥头、`token=` 赋值）。

### 4.4 仓库卫生

`.gitignore` 建议补充（当前缺失项）：

```gitignore
reports/
index/entities.json
docs/REVIEW_BUNDLE_CACHE_FP.md
*.local.json
*.local.md
```

可选治理（需用户决策）：`index/ch*.json` 与 `agentmode/traverse/data/*.jsonl` 的跟踪策略；若移出跟踪，需先确认生成流程与兼容性，避免破坏现有构建。

### 4.5 安全

- 保持"仓库内零凭据"现状：本次全历史扫描凭据类规则 0 命中，这是最重要的既有资产，任何新增门禁不得引入 Token 明文。
- 立即：给 `main` 开分支保护；`reports/` 出库；报告入库前强制脱敏。
- 近期：启用 GitHub 的 secret scanning / push protection（若公开仓库可用）；补 `SECURITY.md` 说明漏洞报告渠道与"哪些内容不得公开"。
- 中期：把"本机路径不得入库"写成可执行的本地检查脚本（提交前运行），而不是口头约定。

### 4.6 CI 与质量门禁（建议，需验证可行性）

现状是零 CI。建议分两级：

| 层级 | 内容 | 是否可上 GitHub Actions |
|---|---|---|
| L1 构建冒烟 | `dotnet build` 解决方案 + 纯静态自测（不依赖游戏本体） | 可以（需确认 UTMT 等第三方依赖的获取方式与许可） |
| L2 实机验收 | `_test/autotest.ps1`（切换输入法、合成按键、截图） | **不可以**：依赖 Steam 游戏本体与交互式桌面，只能本地跑 |

最小 workflow 草案（仅 L1，需先验证依赖）：

```yaml
name: build
on:
  pull_request:
  push:
    branches: [main]
jobs:
  build:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '9.0.x'
      - run: dotnet build -c Release
      - run: pwsh -File test.ps1 -BuildOnly   # 需确认脚本已有该开关，否则拆分出构建子集
```

注意：如果 `test.ps1` 默认会碰游戏目录或写注册表，必须先拆出"纯构建"子命令再上 CI；否则 CI 会失败或产生副作用。

### 4.7 文档与协作

- 补 `CONTRIBUTING.md`：分支命名、提交格式、报告规则、脱敏要求、构建与测试步骤。
- 补 `SECURITY.md`：漏洞报告渠道、禁止公开的内容清单、历史路径问题的处理口径。
- 补 PR 模板：检查清单（只含预期文件 / 已脱敏 / L1 门禁通过 / 未夹带游戏资源）。
- README 已有构建与快速开始，建议只补"环境要求（.NET 9、UTMT 依赖来源）"与"CI 状态"两节。

## 5. 建议实施顺序与风险

| 顺序 | 动作 | 级别 | 风险 / 前置条件 |
|---|---|---|---|
| 1 | 补 `.gitignore`（`reports/`、`index/entities.json` 等） | P1 | 低风险；只影响未跟踪文件；需确认 `index/entities.json` 确为生成物 |
| 2 | 开启 `main` 分支保护（禁直推、要求 PR 与状态检查） | P1 | 需管理员权限；开启后必须改用 PR 流程，避免"推不上去"阻断工作 |
| 3 | 建立任务分支 + PR 流程（先从小范围开始） | P1 | 需要改变习惯；建议先在下一个任务上试运行 |
| 4 | 报告脱敏检查脚本 + `docs/reviews/` 规则 | P1 | 需确定检查规则清单，避免误报阻塞 |
| 5 | 补 CONTRIBUTING / SECURITY / PR 模板 | P2 | 低风险 |
| 6 | 增加 L1 CI（构建冒烟） | P2 | 依赖 UTMT 可获取性与 `test.ps1` 可拆分性，需先验证 |
| 7 | 大文件与运行时日志治理 | P2 | **较高风险**：移动已跟踪文件会影响构建/历史；需用户决策并单独排期 |
| 8 | 版本号 / Tag 对齐、topics、Release | P3 | 需用户决定发布节奏 |

总体风险判断：

- **最高风险是公开仓库里的路径类信息已随历史公开**，且用户已明确禁止强推与历史重写，因此只能"停止新增 + 声明边界 + 可选地在新提交中替换文档表述"，不能追溯消除。
- **第二风险是分支保护与直推习惯冲突**：开启保护后，现有"直接 push main"的工作方式会被拒绝，需要先准备 PR 流程与替代通道（例如管理员旁路），否则会阻塞后续任务。
- **第三风险是仓库体积治理误伤构建**：`index/ch*.json` 等可能被构建或运行期读取，移出跟踪前必须确认生成与部署路径。

## 6. 本次实际执行记录

### 6.1 只读审计（已完成）

- `git status -sb`、`git log`、`git ls-remote`、`git rev-list --left-right --count`、`git ls-files`、`git for-each-ref` 等只读命令。
- GitHub REST API 匿名只读：仓库元数据、分支、保护状态、workflows、releases、PR/Issue 计数。
- 对未推 diff、未跟踪文件、HEAD 树、远端树、全历史 diff 做敏感信息与路径扫描。
- 未修改任何已跟踪文件、未暂存、未提交、未推送、未改动任何 GitHub 设置。

### 6.2 报告提交与推送

- 分支：`review/github-repository-audit`，基线为远端默认分支 `main` 的 `8c9aca4…`（不是本地 main 的 `80ebf17…`），未带入任何 Task 56–78 开发提交。
- 推送前核对：`git diff --stat origin/main..HEAD` 只有 1 个文件 `docs/reviews/GITHUB_REPOSITORY_AUDIT.md`（+306 / -0）；`git status --porcelain` 无其他改动；远端不存在同名分支。
- 提交哈希（本报告首次提交；本节由紧随的一个仅修改本文件的补充提交回填）：`4da2bda8e166347f31d640a901966b51dd93a914`
  - 提交信息：`docs(review): add GitHub repository audit report (task79-gh)`
- 推送结果：`git push origin HEAD:review/github-repository-audit` 成功，远端返回 `* [new branch] HEAD -> review/github-repository-audit`，`PUSH_EXIT=0`（2026-12-05 14:45 +08:00 前完成）。
- 远端验证（2026-12-05 14:45:03 +08:00）：
  - `git ls-remote --heads origin review/github-repository-audit` = `4da2bda8e166347f31d640a901966b51dd93a914`
  - GitHub Compare API `main...review/github-repository-audit`：`status=ahead`、`ahead_by=1`、`behind_by=0`、`files=1`，唯一变更文件为 `docs/reviews/GITHUB_REPOSITORY_AUDIT.md`（+306 / -0，`status=added`）
  - Contents API 读取该文件成功（约 21 KB）
- 分支可访问链接：https://github.com/doge-e/Neutraled/tree/review/github-repository-audit
- 报告文件链接：https://github.com/doge-e/Neutraled/blob/review/github-repository-audit/docs/reviews/GITHUB_REPOSITORY_AUDIT.md
- 说明：本文件在推送前无法写入自身哈希，因此本节通过一个紧随其后的、仅修改本文件的补充提交回填；分支最终 HEAD 为该补充提交。

### 6.3 未执行（受任务边界限制）

- 未推送 22 个开发提交（Task 56–78），未推送 `main`。
- 未创建/修改 Tag、Release、分支保护、Actions 权限、仓库可见性。
- 未提交 `reports/` 下任何本地报告、未跟踪文件与游戏资源。

## 7. 未完成事项及原因

| 事项 | 原因 |
|---|---|
| 远端源码（Task 56–78）同步 | 任务未授权推送整段源码历史；仓库为公开仓库，需先由用户确认内容范围与公开风险 |
| 已公开历史路径的清理 | 用户明令禁止强推与历史重写；只能通过后续提交与新文档约定收敛 |
| 分支保护 / Actions 权限 / 可见性调整 | 任务只允许读取与建议，不得擅自修改仓库设置；需管理员在 GitHub 设置页操作 |
| CI 落地 | 需先验证 UTMT 等第三方依赖在 CI 环境的获取方式，并把 `test.ps1` 拆出纯构建子集；本次仅给建议与草案 |
| `index/ch*.json`、`agentmode/traverse/data` 治理 | 涉及构建/运行期依赖与可能的第三方数据边界，需用户决策后单独排期 |
| 版本号与 Tag 对齐 | 需用户确定发布节奏与版本号唯一来源 |

## 附录 A：关键证据摘要

| 证据 | 结果 |
|---|---|
| `git status -sb` | `## main...origin/main [ahead 22]`，无已修改/已暂存 |
| `git rev-parse HEAD` / `origin/main` | `80ebf17…` / `8c9aca4…` |
| `git rev-list --left-right --count origin/main...HEAD` | `0	22` |
| 远端分支 | 仅 `refs/heads/main` = `8c9aca4…`；`HEAD` symref 指向 `main` |
| `ssh -T git@github.com` | 认证成功（doge-e 身份），无 shell |
| API `/repos/doge-e/Neutraled` | `private=false`、`visibility=public`、`default_branch=main`、`size=12378` KB |
| API `/branches/main` | `protected=false` |
| API `/actions/workflows` | 空列表 |
| API `/actions/permissions`、`/branches/main/protection` | HTTP 401（匿名不可读） |
| 已跟踪文件 | 972 个，27.5 MB（`.gml` 413、`.cs` 271、`.md` 57、`.py` 71） |
| 提交消息规范 | 171/194（88.1%）Conventional；23 条 `Task NN:`；26.3% 含任务号 |
| 未推 diff 扫描 | 凭据/路径类规则 0 命中（757,947 字符） |
| 远端 main 树扫描 | 本机用户目录路径 54 处 / 22 文件 |
| 全历史扫描 | 本机用户目录路径 163 处；凭据/私钥/Token 模式 0 命中 |

## 附录 B：敏感信息扫描口径

- 凭据类：`ghp_`、`github_pat_`、`AKIA`、`sk-`、`-----BEGIN … PRIVATE KEY-----`、`passwords*=`、`tokens*=`（字符串赋值形态）等。
- 本机路径类：用户目录绝对路径、`AppData`、Steam 库路径、私有工具目录名。
- 网络类：内网地址段与回环地址。
- 扫描对象：未推 22 提交 diff、28 个未跟踪文件、HEAD 树文本文件、远端 main 树文本文件、全历史 diff（62.8 MB）。
- 说明：规则为启发式，命中需人工复核；报告只统计命中数量与文件分布，不复述具体内容。
