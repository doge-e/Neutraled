# MER 代码工作区（live 脚本编辑）

MER 中心区顶部有一条「地图 | 代码」切换条，按 **F8** 也可以在两侧互切（视图菜单里有对应勾选项）。
「代码」这一侧就是原 `Neutraled/studio` 的脚本编辑器搬进来的版本：左边文件树、中间编辑器、底部日志。

## 为什么并进来

studio 原本是个独立小窗口，只有「树 + 代码 + 日志」三块。改 mod 的时候经常是
「在 MER 里看实体 / 改对话 → 发现要改一段 live 脚本 → 切窗口」，两个程序来回切。
并进 MER 后：同一个窗口里既能看到 data.win 的房间与实体，也能改 live 脚本，并且脚本保存的是
**Neutraled/live 下的 .ntl/.gml 源文件**，不是 data.win（两套 dirty 状态互不影响）。

## 布局

| 区域 | 内容 |
| --- | --- |
| 左 | 文件树四根：`原版代码（只读）· chN`（从 data.win 反编译出来的游戏本体代码，橙色）/ `live`（运行时脚本，改完热重载）/ `mods`（编译期 mod）/ `docs`（文档）。后三根只收 `.ntl `.gml `.json `.txt `.md `.ini`，递归深度 ≤6；原版根只列 `.gml`、展开到哪读到哪。树上方是「过滤原版代码（按文件名）」输入框。 |
| 中 | 编辑器：行号 + 语法着色 + 折行（默认开）+ 补全。 |
| 下 | `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log` 的尾部，2 秒轮询；只有原本就贴在底部时才自动滚，方便翻旧日志。 |

## 编辑器

- **着色**：`CodeSyntax.Build()` 六条规则，按优先级依次是 注释 → 字符串 → 关键字 → 内置函数 → 限定名（`a.b`）→ 数字。
  注释与字符串必须排在最前面，否则字符串里的 `if`、数字会被二次上色。
  配色取 VS Code Dark+ 的近似值（注释 (106,153,85)、字符串 (206,145,120)、关键字 (86,156,214) Bold、
  内置 (220,220,170)、限定名 (197,134,192)、数字 (181,206,168)）。
- **行号**：自绘在左侧 gutter，用 `GetFirstCharIndexFromLine` + `GetPositionFromCharIndex` 定位，
  所以折行、横向滚动、缩放字号都不会错位。
- **折行**：默认开（反编译出来的语句经常很长，不折行只能横向拖着读）；`WordWrap` 关掉时改双滚动条。
- **补全**：`Ctrl+Space` / `Ctrl+J` 弹出。候选 = 内置函数 + `Neutraled/api-registry.json` 里的宿主函数、
  对象，以及各 mod 的 `命名空间.函数`（改完 mod 后点工具栏「补全」或重开工作区刷新）。
- **字号**：`Ctrl+滚轮`（7–22pt）。

## 快捷键

| 键 | 作用 |
| --- | --- |
| F8 | 地图 ↔ 代码 切换 |
| Ctrl+N | 新建脚本（在编辑器里时；焦点在文件树上时留给 TreeView） |
| Ctrl+O | 打开文件 |
| Ctrl+S | 保存**当前脚本**（UTF-8 无 BOM）。注意在地图侧 Ctrl+S 存的是 data.win。 |
| Ctrl+Space / Ctrl+J | 补全 |
| Shift+F6 | 热重载（写 `Neutraled/reload.flag`，游戏下一帧重载 live 脚本，不用重启） |
| Enter / 双击 | 文件树上打开选中的文件 |

## 原版代码（只读入口）

代码视图的左树顶部多一根 **原版代码（只读）· chN**（橙色），和 `live` / `mods` / `docs` 明确分开。
它来自**当前打开的 data.win**，用于「读原版逻辑 → 对照着改自己的脚本」，全程不碰 data.win。

**导出与缓存**

- 工具栏「导出原版」→ 后台起一个子进程 `ntl-gui.exe mapedit dump-code <data.win> <目录>`
  （进程内调用时回退成 `dotnet <dll> mapedit dump-code …`），stdout/stderr 逐行回贴状态栏，界面不阻塞。
- 目录 = `%APPDATA%\Neutraled\mapedit\vanilla\chN\`（**按章隔离**，ch1..ch5 各一份互不覆盖），
  产物是 `scripts/ objects/ rooms/ child/ orphan/*.gml` + `index.tsv` + `assets.tsv` + `globals.txt` / `strings.txt` / `functions.txt`。
- ch2 实测：**3559 个文件 / 14.5 MB / 约 40 秒**。导出完成后树自动从「未导出」变成五个子目录。

**过期检测（`index.tsv` 存在 ≠ 树是当前 data.win 的）**

导出目录按章复用，而每次 `--deploy` 都会重写 `chapterN_windows/data.win`（脚本、资源索引全变）。
只看 `index.tsv` 的话，下次打开 MER 会继续拿上次导出的旧树，界面上没有任何提示 ——
拿旧代码对照原版行为、或照抄旧资源索引，都是**静默错**，比报错难发现得多。

所以 `dump-code` 会把来源身份作为额外几行追加进同目录的 `summary.txt`（不新增文件）：

| 字段 | 含义 |
| --- | --- |
| `source` | 导出时用的 data.win 绝对路径 |
| `sourceLength` | 该文件字节数 |
| `sourceMtimeUtcTicks` | 该文件 `LastWriteTimeUtc.Ticks` |
| `sourceSha1` | 该文件 SHA1（诊断用，MER 比对时不重算） |
| `sourceChangedDuringExport` | 只在导出期间源文件被改过时写 `yes`（同时往 stderr 打一行警告）；字段缺失 = 没变过 |

MER 打开树时用「来源路径 + 大小 + 修改时间」比对当前 data.win，得到四态（`VanillaSource.Compare`）：

- **Suspect（导出期间变化）** —— 导出记录自己说这次导出期间 data.win 被改过（`sourceChangedDuringExport=yes`），
  或该字段的值读不懂（既不是 `yes/true/1` 也不是 `no/false/0`）。标题变
  `原版代码（只读）· ch2 · ⚠ 导出期间变化`（红色），子目录前插两行：`⚠ <原因>`（红色）与
  「不能当当前 data.win 的代码用；点工具栏「导出原版」重导一次」（灰色），tooltip 末尾写「建议重新导出」。
  **这一态优先于大小/时间比对**：即使两者都和当前 data.win 对得上也不判 Fresh —— 半旧半新的树比纯旧树更容易骗人。
  凭据就是导出那一刻的二次 stat：写进 summary 之后再 stat 一次，大小或 mtime 变了才落这个标记。
- **Fresh** —— 根节点照旧 `原版代码（只读）· ch2`（橙色），不额外提示。
- **Stale** —— 标题变 `原版代码（只读）· ch2 · ⚠ 已过期`（红色）；子目录前面先插两行：
  `⚠ 已过期：<原因>`（红色）与「点工具栏「导出原版」重跑一次即可更新；ch2 实测约 40 秒」（灰色）；
  根节点 tooltip 末尾也有同一句。原因分三种：换了 data.win 路径 / 大小从 A 变 B / 修改时间从 T1 变 T2。
- **Unknown** —— 标题加 `· 未校验`（灰色），说明是「没有导出记录（旧版本导出的树）」「当前没有打开 data.win」
  或「记录的 data.win 已经不在」。点一次「导出原版」就会补上来源记录。
  本功能之前导出的树天然属于这一态（`summary.txt` 里没有这几行），不会被误判成 Fresh。
- 老 `summary.txt` **缺** `sourceChangedDuringExport` 字段时按「没变过」处理（仍走正常的来源比对）；
  只有「有值但读不懂」才升级成 Suspect —— 前者是兼容，后者是有记录却不可信，不能混为一谈。

**为什么不重算哈希**：打开 MER 时不该为 68 MB 的 data.win 多花一次全量读盘；用大小 + 修改时间
对「部署重写 data.win」这个真实场景足够（部署一定会改这两个里的至少一个）。
代价是「大小和修改时间都没变、内容却变了」的复制方式（`robocopy /COPYALL` 这类保留时间戳的工具）检测不出来 ——
`sourceSha1` 留在 `summary.txt` 里就是给这种情况手工核对的。

**只读语义（重要）**

- 双击 / Enter 打开 → 编辑器 `ReadOnly = true`，右上角文件标签显示 `原版 · <文件名>`，
  着色、行号、折行、补全、字号照旧可用。
- `Ctrl+S` **不会写盘**（也不会保存 data.win）：状态栏提示「原版代码是只读的（来自 data.win）」，文件 mtime 不变。
- 原版代码**不参与脚本 dirty，也不参与 data.win dirty**：打开/浏览原版代码后关窗口、切「地图 ↔ 代码」都不会问「要不要保存」。
  （脚本 dirty 与 data.win dirty 仍是两套，见上一节。）

**定位**

- **按文件名过滤**：树上方的输入框，260 ms 防抖，只列文件名命中的 `.gml`（上限 3000），
  根节点标题会变成 `原版代码（只读）· ch2 · 过滤「obj_mainchar」→ N 个文件`；清空恢复完整树。
- **全文搜索**：工具栏「搜原版」用过滤框里的关键字逐行扫全章 `.gml`（上限 800 处命中），
  结果按 `相对路径:行号` 列在树里（悬停看该行文本），**双击跳到那一行**（选中整行并滚动到位）。
- 树是**按需加载**的：只列目录名，展开一个目录才读磁盘，三千个文件不会拖慢打开。
- 反编译出来的 `.gml` 顶部有 `// 资源索引已按 data.win 解析为名字` 注释；解析不到的资源仍是数字索引。

**已知限制**

- 树只索引 `.gml`（`index.tsv` / `assets.tsv` 等要「打开目录」去资源管理器看）。
- 导出是整章全量，没有单文件增量：换了 data.win 要重新点一次「导出原版」才能看到新内容（会覆盖同目录）。
  忘了重导不会静默出错：树会标 `⚠ 已过期` 并说明原因（见上一节）。
- ch1 的 dump 不带 `assets.tsv`，所以 ch1 原版代码里的对象/脚本索引仍是数字（可读性差些，与 `mapedit dump-code` 的老问题一致）。

## 与 data.win 的关系

代码工作区只读写 `Neutraled/live`、`Neutraled/mods`、`Neutraled/docs` 下的源文件；
不动打开的 data.win。退出 MER 时如果脚本有未保存改动，会先问一句（Yes/No/Cancel），
和 data.win 的保存确认是两套。

## 已知限制

- 文件树只到 6 层、只认上面那几种扩展名；`live` 之外的临时文件不会出现。
- 超过 20 万字符的文件不上色（避免卡顿），仍可正常编辑。
- MER 最小窗口宽度（1080）下工具栏按钮会被挤，建议保持默认 1520 宽。

## 五个容易踩的实现坑（改这块代码前先看）

1. **上色会让 RichTextBox 触发 `TextChanged`**：`Highlight()` 里的 `SelectionColor` / `SelectionFont`
   赋值会被控件当成内容变化。若不屏蔽，打开文件立刻被判为「未保存的改动」，而且
   `TextChanged → 定时器 → Highlight → TextChanged` 会自激。现在用 `_painting` 旗标在
   `Highlight()` 全程置位，`TextChanged` 里看到它就 `return`。
2. **`WM_SETREDRAW` 关掉再打开后不一定自己重画**：表现为「有行号、没文字」（行数对，字看不见），
   点一下编辑器或 `Ctrl+A` 才出来。修法是在恢复重绘后显式 `_box.Invalidate()`。
   这两条都是 1.2.1 收尾时真机验出来的。
3. **焦点在代码工作区里时，按键不能被全局键位表抢走**：`EditorForm.ProcessCmdKey` 原来只看
   `ActiveControl is TextBoxBase`，而过滤框 / 编辑器都嵌在容器里，直接子控件是容器，
   于是 `Ctrl+A` 被解释成「全选实例」、`Delete` 被解释成「删除选中实体」——在「过滤原版代码」
   框里打字就删掉了房间实例、data.win 变脏（真机踩过一次，幸好没保存）。
   现在两处都修了：`_codeWorkspace.Visible` 分支里若 `_codeWorkspace.ContainsFocus` 就直接
   `return base.ProcessCmdKey(...)`，以及 `editingText` 改成用 `FocusedLeaf()` 逐层找真正的焦点控件。
4. **改 `summary.txt` 的格式要同时改 `VanillaSource.Read` 的容错**：它按 `key<TAB>value` 逐行解析，
   认不出 / 缺字段就 `return null`，对应「未校验」，**不猜**。新增字段只能追加，不能改已有键名
   （老树还在磁盘上，改成不认就会把 Fresh 打回 Unknown，虽然后果只是多提示一次重导）。
   单字段的容错要写清楚：`sourceChangedDuringExport` 缺字段按「没变过」走正常比对，
   有值但读不懂（不是 yes/true/1 也不是 no/false/0）升级 Suspect —— 别把这两种合成一种。
5. **原版代码树是自绘的（`OwnerDrawText`），节点颜色必须走 `CodeWorkspace.TreeTextColor`**：
   `BuildTree()` 设了 `DrawMode = TreeViewDrawMode.OwnerDrawText` + `DrawNode` 自己刷背景，
   早期版本在 `DrawNode` 里把前景色写死成「选中=亮 / 有子节点=亮 / 叶子=灰」，
   节点上设的 `ForeColor`（橙=当前、红=过期、灰=未校验）**全被吞掉** —— 代码里明明是红色，
   界面上却是白的，提示等于不存在（这个 bug 一直活到 1.2.1 才发现，因为光看代码看不出来）。
   现在统一走 `TreeTextColor(node)`：选中优先 → 显式红/橙优先 → 其余沿用原观感。
   **新增告警色一律给节点 `ForeColor`，别在 `DrawNode` 里另写规则**；自测 `codews` 组有 3 条断言钉住它。
