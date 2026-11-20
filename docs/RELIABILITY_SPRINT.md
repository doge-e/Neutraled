# 可靠性维护冲刺报告（RELIABILITY_SPRINT）

> 任务：让 Neutraled 更可靠、更易验证、更易维护（不做新功能）。
> 日期：2026-11-20 · 分支：main · 本轮提交：`6f2ddce`（未推送、未打 tag）
> 结论：**确认并修复 2 个正确性缺陷**（部署缓存指纹在发布布局 / 开发布局下双重失效），
> 各自附带可复现的隔离回归测试；正式发布产物、用户存档、Mods、索引数据全部未改动。

---

## 1. 基线与工作区状态

| 项 | 值 |
|---|---|
| 仓库 | `C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled` |
| 分支 / 起点 HEAD | `main` / `1374204`（任务 03：发布替换失败恢复） |
| origin/main（本地引用） | `ffd23e1`，本地领先 2（未 fetch 远端） |
| 任务前工作区 | 仅 `?? index/entities.json`（任务前既有、只读） |
| 工具链 | dotnet **9.0.320**（`C:\Users\doge_e\.dotnet`，需 `DOTNET_ROOT`） |
| 保护基线（任务前 → 任务后） | `bin\ntl-gui.exe` 64,185,267 B / `2CFC206B17B7786D` → **不变** |
| 正式发布目录 | `…\release\Neutraled-1.2.1` 1021 files / 92,629,435 B → **不变** |

受保护的用户数据核对（任务后实测）：`index\entities.json` 4,976,971 B（mtime 11-18 14:15，未变）、
`mods/` 1 目录 + `mods.off/` 39 目录（未变）、`%LOCALAPPDATA%\DELTARUNE\filech*` 36 文件 678,258 B（未触碰）。

## 2. 审查过的候选问题与优先级理由

| # | 候选 | 结论 | 优先级理由 |
|---|---|---|---|
| A | 发布/安装布局下 `api=`/`fonts=` 指纹恒为 `noapi`/`nofonts` | **确认缺陷，已修** | 改 `api/*.gml`、字体包后部署签名不变 ⇒ `--launch`/`--deploy` **静默复用旧缓存**、跑旧 API；用户日常双击 `bin\ntl-gui.exe`，无感中招，只能靠 `--force` 规避 |
| B | 开发布局下 `build=` 指纹只指向 `dotnet.exe`（或只算入口程序集） | **确认缺陷，已修** | 改 `builder/Injector.cs` 等部署/注入逻辑后签名不变 ⇒ 静默用旧注入补丁；开发者改代码却不生效，排查成本极高 |
| C | `AssetRoot()` 判据（含 `api` + 同层 `builder/fonts/lang`）可能误匹配无关目录 | 评估后接受 | 从 exe 目录向上最近优先、最多 8 级；误命中需伪造同名结构，概率极低；有回退路径 |
| D | `docs/AUDIT_01.md` 的 N2/M2：api 指纹用「大小+时间」而非内容哈希 | **明确不改** | 改哈希口径会让每次 `git checkout` 都强制全量重部署；真正触发需「保时间戳复制文件」这种非常规操作，收益低风险高 |
| E | 发布脚本 swap 回滚（任务 03 刚修） | 复核通过，无新问题 | `tools/package.ps1` 已改为 staging + `.bak-<ts>` + 恢复校验 + 失败保留全部可恢复内容 |

## 3. 每项改动的文件 / 原因 / 效果

### 改动 1 — 资产根定位（缺陷 A）
- 文件：`builder/Cache.cs`
- 原因：`ApiFingerprint()` / `FontsFingerprint()` 用
  `Path.Combine(AppContext.BaseDirectory, "..","..","..","..","api")`，只对开发布局
  `<Neutraled>\gui\bin\Release\net9.0-windows\` 成立；发布/安装布局
  `<Neutraled>\bin\ntl-gui.exe` 上溯 4 级 = `C:\Program Files (x86)\Steam\steamapps\api`（不存在）。
- 改动：新增 `private static string? AssetRoot()` —— 从 `AppContext.BaseDirectory` 向上最多 8 级，
  找「含 `api` 子目录、且同层有 `builder`/`fonts`/`lang` 之一」的目录；命中返回该目录，
  否则 `null`（回退旧「上溯 4 级」行为）。两个指纹函数改为优先用 `AssetRoot()`。
- **public 签名不变**，调用点（`SignatureRaw` 的 `api=`/`fonts=`、`--cache-check` 显示）未动。

### 改动 2 — 构建器指纹（缺陷 B）
- 文件：`builder/Cache.cs`
- 原因：`BuilderFingerprint()` 用 `Environment.ProcessPath`；开发布局
  （`dotnet ntl-gui.dll`）下指向 `dotnet.exe`（长度/mtime 固定）。**且**即使改用入口程序集，
  入口是 `ntl-gui.dll`（179 KB、很少重建），真正的部署/注入逻辑在 `ntl-builder.dll`（1.6 MB）。
- 改动：同时纳入「入口程序集」与「本程序集（`typeof(Cache).Assembly`）」的 `长度@mtime`，
  以 `|` 连接；两者都取不到时回退 `Environment.ProcessPath`（单文件发布 `Location` 为空 ⇒ 行为同旧版）。

### 改动 3 / 4 — 两项隔离回归测试（新增）
- `tools/cache-asset-root-test.ps1`（T1–T5）：在 `%TEMP%` 复制 dev 产物 + `api/` + `fonts/`
  构造模拟发布布局，断言指纹非 `noapi`、与 dev 一致、随 api 文件变化、缺失时降级。
- `tools/cache-build-fp-test.ps1`（S1/S2/S2b/S3）：只改 `ntl-gui.dll` / `ntl-builder.dll` 的 mtime
  （内容不动），断言状态签名变化，最后恢复并断言回到基线。
- 两个脚本都**不碰真实缓存、不碰正式发布产物**（gameRoot 用 `%TEMP%`），退出码 0/1/2。

## 4. 修复前后行为差异

| 场景 | 修复前 | 修复后 |
|---|---|---|
| 发布布局 `--cache-check` 的 `api 指纹` | `noapi` | `685abc4d36f9cdfc`（与 dev 一致） |
| 发布布局 `fonts 指纹` | `nofonts` | 正常哈希 |
| 改 `api/*.gml` 后（发布布局） | 签名不变 ⇒ 静默复用旧缓存 | 签名变化 ⇒ 自动重新部署 |
| dev 布局改 `builder/*.cs` 重建后 | 签名不变（`dotnet.exe` 固定 / 只看 `ntl-gui.dll`） | 签名变化（`ntl-builder.dll` 入签名） |
| dev 布局状态签名 | `686d78bbf434742d` | `6b9531fdc27cd3ca`（口径变化，属预期） |
| `api/` 目录缺失 | `noapi`，exit 0 | 不变（T5 守护） |
| 单文件发布 | 用发布 exe 指纹 | 不变（`Location` 空 ⇒ 回退 `ProcessPath`） |

⚠️ **重要边界**：本轮**没有重新打包**（任务明确禁止覆盖 `bin\ntl-gui.exe` 与正式发布目录），
因此现存的 `bin\ntl-gui.exe`（`2CFC206B…`）与正式包 `install\ntl-gui.exe` **仍是旧逻辑**；
修复只在下次打包后对用户生效。这一点已列入「未完成工作」。

## 5. 测试命令与实际结果

| 命令 | 修复前 | 修复后 |
|---|---|---|
| `dotnet build gui\Neutraled.Gui.csproj -c Release` | — | **0 错误** / 39 警告（均既有） |
| `dotnet build builder\Neutraled.Builder.csproj -c Release` | — | **0 错误** / 0 警告 |
| `powershell -File tools\cache-asset-root-test.ps1` | T1 PASS、**T2/T3/T4 FAIL**（api=noapi）→ exit 1 | **T1–T5 全 PASS** → exit 0 |
| `powershell -File tools\cache-build-fp-test.ps1` | S1 PASS、**S2 FAIL**（base=touched）→ exit 1 | **S1/S2/S2b/S3 全 PASS** → exit 0 |

关键实测值：
- 资产根：`dev api=685abc4d36f9cdfc`、`pub api=685abc4d36f9cdfc`、改文件后 `7b4c738a723fc2ea`、缺失时 `noapi`。
- 构建器指纹：`base=6b9531fdc27cd3ca` → touch `ntl-gui.dll` = `1d15514cd6d68b0f` → touch `ntl-builder.dll` = `cc094d960e6668e2` → 恢复 = 基线。
- **未执行**：`tools/verify-all.ps1` 全量验证（会部署并启动游戏，超出本任务边界）、单文件发布实测（需打包，被禁止）。

## 6. 代码复查发现、已知风险、未覆盖场景

**复查中发现并修掉的问题（自我纠正）**
- 改动 2 的**初版只算入口程序集**，我实测 `touch ntl-builder.dll` 后签名**仍不变** ⇒ 缺陷实质未修好；
  已扩展为「入口 + 本程序集」，并给测试补了 S2b 断言。这正是 Phase 3 独立复查的价值。
- 编辑期事故：改 `.ps1` 后丢了 UTF-8 BOM（PS 5.1 按 ANSI 解码导致中文乱码 + 解析错误）；
  已用字节级补回 BOM，并用 `[Parser]::ParseFile` 验证 0 错误。**教训：改仓库 .ps1 必须保 BOM**。

**已知风险**
- `AssetRoot()` 判据可能误匹配「恰好含 api/ 且同层有 lang/ 的无关目录」；概率低，且从 exe 向上最近优先。
- `AssetRoot()` 未做进程内缓存，每章部署多几次 `Directory.Exists`（微秒级，可忽略）。
- 签名口径变化 ⇒ 升级后**首次** `--launch`/`--deploy` 会重新部署一次（安全方向，属预期）。

**未覆盖**
- 单文件发布的 `Assembly.Location` 为空的路径只做了代码推理，未实测（需打包）。
- 权限受限 / 跨卷目录下的 `AssetRoot()` 行为未测（有 `try/catch` 与回退）。
- `docs/AUDIT_01.md` 的 N2/M2（内容哈希）仍是已知限制。

## 7. 本地提交记录与最终工作区状态

```
6f2ddce fix(cache): 部署签名的 api/fonts/build 指纹在发布布局与开发布局下失效
        builder/Cache.cs                |  75 ++++++++++++--
        tools/cache-asset-root-test.ps1 | 131 +++++++++++++++++++++
        tools/cache-build-fp-test.ps1   | 119 +++++++++++++++++
        3 files changed, 325 insertions(+), 8 deletions(-)
1374204 fix(tools): 发布替换失败时自动恢复原正式目录…（任务 03，未推送）
```

最终工作区：`?? index/entities.json`（任务前既有、只读、未提交）。
**未推送远端、未创建 tag。**

## 8. 未完成工作与下一轮最值得做的任务

1. **重新打包并覆盖 `bin\ntl-gui.exe`**（本轮禁止）：让缺陷 A/B 的修复真正到达用户；
   打包后建议跑一次 `--cache-check` 确认发布布局打印 16 位 api 指纹。
2. 把两项回归测试挂进 `tools/verify-all.ps1`，让日常验证自动覆盖缓存指纹。
3. （可选，需权衡）N2/M2：api 指纹改「内容哈希」需同时解决 `git checkout` 后 mtime 变化
   带来的强制重部署，建议单独任务评估。
4. `docs/AUDIT_01.md` 的 N1 结论（「改 api 正常情况下会自动失效」）应标注：**仅在开发布局成立**，
   发布布局已由 `6f2ddce` 修复。

## 9. 保护性确认（任务后实测）

- `bin\ntl-gui.exe`：64,185,267 B / `2CFC206B17B7786D` —— **与任务前完全一致，未覆盖**。
- 正式发布目录 `…\release\Neutraled-1.2.1`：1021 files / 92,629,435 B，`install\ntl-gui.exe`
  64,123,791 B（mtime 11-18 09:50）—— **未修改、未替换**。
- `mods/`（1 目录）、`mods.off/`（39 目录）、存档 `filech*`（36 文件 678,258 B）、`dr.ini`、
  `index\entities.json`（4,976,971 B）—— **均未修改**。本轮只写 `builder/Cache.cs`、
  `tools/cache-*-test.ps1`、`docs/RELIABILITY_SPRINT.md` 与 `gui|builder\bin\Release\` 构建产物。
