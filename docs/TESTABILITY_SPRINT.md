# MER 可测性冲刺报告（TESTABILITY_SPRINT）

> 任务：让 MER（mapedit）的自测**可分组单跑**，作为后续拆 `EditorForm` 的前置（不加新功能、不改任何断言内容）。
> 日期：2026-11-20 · 分支：main · 起点 HEAD `b10e0bc`
> 结论：`mapedit-test` 现在支持 `--list-groups` / `--filter <组>`；20 组逐组跑合计 **854 PASS = 全量 854 PASS**，
> 断言内容零改动；顺带给缓存指纹回归脚本加了「T5 不许指向真实仓库 api」的守卫。

---

## 1. 基线与工作区状态

| 项 | 值 |
|---|---|
| 仓库 | `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled` |
| 分支 / 起点 HEAD | `main` / `b10e0bc`（本地 ahead 5，未推送） |
| 任务前工作区 | `?? docs/REVIEW_BUNDLE_CACHE_FP.md`、`?? index/entities.json`（任务前既有，未纳入本次提交） |
| 工具链 | dotnet **9.0.320**（`C:\Users\doge_e\.dotnet`，运行前需 `$env:DOTNET_ROOT`） |
| 自测基线（任务前） | `mapedit-test` 全量 **854 PASS / 0 FAIL / 1 SKIP**，不可按组跑 |
| 受保护数据 | `api/` 414 files/879,204 B/hash `ca7e3a00…`、`fonts/` 15 files/1,323,715 B/hash `75e867d6…`：**任务前后一致** |
| 用户存档 / Mods | `%LOCALAPPDATA%\DELTARUNE\filech*`、`mods/\`、`mods.off/`：**未触碰** |

## 2. 为什么先做这一步

- `docs/AUDIT_01.md` 的 P3 建议：`mapedit/src/ntl-mapedit/EditorForm.cs` 已经过大（单文件、多职责），拆分是下一步最大的可维护性收益；
  但它被 `MapeditSelfTest.cs`（3186 行、单一 `Run()` 方法）保护 —— **任何一次拆分失败都只能看到「854 PASS 变成 850 PASS」，无法定位是哪一块断了**。
- 所以先做「可分组」，让重构时的失败能收敛到 20 个语义组之一；这一步只动**测试脚手架**，不动编辑器行为，风险可控。

## 3. 改动清单

| # | 文件 | 改动 |
|---|---|---|
| 1 | `mapedit/src/ntl-mapedit/MapeditSelfTest.cs` | 3186 → 3314 行：`Run()` 增加 `filter` 参数重载；54 个段注释落成 **20 个组**，每段代码用 `if (Want("id")) { … }` 包裹；新增 `GroupSpec` / `Groups` / `ListGroups()` |
| 2 | `mapedit/src/ntl-mapedit/Program.cs` | `mapedit-test` 分支改为手工解析 `--list-groups` / `--filter <组>`；用法行与 `--help` 文案同步 |
| 3 | `tools/cache-asset-root-test.ps1` | 新增 T5g 守卫：T5 的 rename 目标必须位于 `%TEMP%` 临时布局内，**拒绝指向真实仓库 `api/`**（含判别力自检 T5g-2） |
| 4 | `docs/TESTING.md` | 入口表格新增「MER 自测」行；常用跑法补 `DOTNET_ROOT` + `mapedit-test` 示例与 `--filter` 用法 |
| 5 | `docs/TESTABILITY_SPRINT.md` | 本报告 |

设计要点（为什么 diff 这么小）：

- 组边界 **直接复用原有的 54 条 `// ---------------- 标题 ----------------` 段注释**，不重新归类断言 —— 保证「断言内容不变」这条硬约束可验证。
- 每段原有代码 **不重新缩进**，只在外面包一层 `if`。这样 diff 全是「新增 `if` 行 + 新增 `}` 行」，review 时一眼能看完，也不会误改断言。
- 三处必须整体成块的段（跨段的局部变量 / 一个 `try` 的配对）已按括号深度合并进同一组：
  段 40–42 → `roomrefs`；段 44–53 → `catalog-static`；段 54–55 → `codews`。其余段各自净括号深度 0，可独立包裹。
- **与 `docs/AUDIT_01.md` P3 原文的差异（有意为之）**：P3 写的是「抽成 `static void Group_*` 方法、列 7 组」。
  实际做法是 `if (Want("id")) { … }` 包裹 + **20 组**，原因：54 段共用同一批 fixture 局部变量（`src`/`workDir`/已打开的 `doc`/路径/共享计数），
  抽方法要么传 20+ 个参数、要么把 fixture 重排到类级静态字段（两者都会扩大 diff 与作用域出错风险）；
  而 `if` 包裹在同一方法内**天然共享作用域**，能力完全等价（可单跑、可定位、逐组合计 = 全量）。
  组数从 7 提到 20 是因为段注释本身就有 54 个语义边界，粗并成 7 组反而让「失败定位」变粗——分组越细，重构时收窄越快。

## 4. 分组一览（20 组）

| 组 id | 覆盖 | PASS |
|---|---|---|
| `file-safety` | FileRole 分类 + baseline 只读 + sidecar 改道 | 36 |
| `doc-roundtrip` | 文档房间排序 + 文本/原版代码 sidecar 往返 | 21 |
| `live-save` | live data.win 原地保存 + sidecar + 房间差分补丁 | 12 |
| `mod-startup` | `.ntlmod` 装机闭环 + 启动默认目标 | 16 |
| `canvas-target` | 画布右键目标锁定 + 重叠对象循环选中 | 34 |
| `backup-rotate` | 备份轮转 `.bak`→`.bak.10` 与 5 分钟节流 | 17 |
| `clone-instance` | 中键克隆实例（新 ID / 原实例不动 / 可撤销） | 16 |
| `backup-save` | 保存备份接线（Save 真生出 `.bak`） | 6 |
| `keymap-transform` | 键位表 + 键盘变换 + Shift 双击选中同类 | 85 |
| `tiles-place` | 瓦片翻转/旋转 + 拖动连续放置 + 多选批量属性 | 64 |
| `autotile` | 自动拼接规则学习 + 落笔邻域修正 | 44 |
| `layers` | 图层锁定 / 批量显隐 / 内容包围盒 | 53 |
| `pipette` | 瓦片中键吸管取格链路 | 14 |
| `editor-files` | 最近打开 + 撤销上限 + 导出房间图片 | 45 |
| `selection-learn` | 从选区学习自动拼接规则 | 25 |
| `ui-feedback` | 菜单说明 + 反馈队列 + 缩略图 + 笔刷历史 | 29 |
| `roomrefs` | 房间引用扫描 / 批量替换 / 删除 / 死亡备份 / 死引用 | 133 |
| `shortcuts` | 键位单一真相源（`MenuShortcuts`） | 42 |
| `catalog-static` | 分类器 / 实体能力 / 动态创建 / 汉化 / 头像 / 剧本 / 反查索引 | 137 |
| `codews` | 代码工作区（studio 合并）+ 原版代码只读 | 25 |

合计 **854**，与全量一致（fixture 准备段不含 `Check`，所以逐组相加恰好等于全量，既不漏也不重）。

## 5. 验证

| 验证项 | 结果 |
|---|---|
| `dotnet build mapedit/src/ntl-mapedit -c Release` | 0 错误 / 16 警告 |
| `dotnet build gui/Neutraled.Gui.csproj -c Release` | 0 错误 / 41 警告 |
| `mapedit-test --list-groups` | 20 组 + `all`，exit 0 |
| `--filter nope-group`（未知组） | exit **2** + 打印组清单（不会静默跳过全部断言） |
| 逐组跑 20 次 | 20/20 exit 0，合计 **854 PASS / 0 FAIL** |
| 不传 `--filter` 全量 | **854 PASS / 0 FAIL / 0 SKIP**，exit 0 |
| `tools/cache-asset-root-test.ps1` | T1–T5 + **T5g-1/T5g-2 PASS**，4.4 s，exit 0 |
| `tools/verify-fast.ps1` | **3/3 PASS**（语法检查 8 个 `.ps1`，含本次改的脚本） |
| `ntl-gui.dll --help --audit` | **224/224**、目录完整 ✓、exit 0（本次只改文案，未增删开关） |

## 6. 踩过的坑（供后续改测试脚本参考）

- **批量改 C# 前先确认文件现状**：两次插入脚本都栽在「基于旧行号 / 旧行数插入」——
  一次是 TypeScript 字符串转义写错（`\\"` 提前结束字面量）导致没生效，一次是守卫落点整体偏移。
  最终做法：`git checkout -- <file>` 回滚 → **单次遍历、按原始行号一次性构建完整输出** → 校验行数与关键行文本再写回。
- **改仓库里的 `.ps1` 必须保留 UTF-8 BOM**（无 BOM 会让 Windows PowerShell 5.1 按 ANSI 解码中文注释，报假语法错误），改完用
  `[System.Management.Automation.Language.Parser]::ParseFile` 验证 0 错误。
- 输出重定向时**不要只看退出码**：`mapedit-test` 的判据是 PASS/FAIL 计数行，退出码只在「未知组 / 参数错」时非 0。

## 7. 下一步（拆 EditorForm 的建议路径）

1. 每次只搬一个语义块（建议顺序：`ui-feedback` → `editor-files` → `layers` → `tiles-place` → `catalog-static`，由低耦合到高耦合）。
2. 每步跑 `mapedit-test --filter <对应组>`（秒级）确认该组仍全 PASS，再跑一次全量确认没有跨组耦合。
3. 若某组需要读 `EditorForm` 的私有状态 → 说明搬错边界，先把状态封装成 `EditorDocument` 的方法，而不是把状态搬到新类。
4. 组 id 一旦被文档/脚本引用就**不要改名**；新增断言请挂到已有组，除非确实产生了新语义域。

## 8. 附：新增一组的最小步骤

1. 在 `MapeditSelfTest.cs` 里用 `if (Want("new-id")) { … }` 包住一段断言（或新增段）。
2. 在 `Groups` 列表里按源码顺序插入 `new GroupSpec("new-id", "一句话说明")`。
3. `--list-groups` 确认出现；`--filter new-id` 确认 PASS 数符合预期；最后跑全量确认总数 = 旧总数 + 新增。
