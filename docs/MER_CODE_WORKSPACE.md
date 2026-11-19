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
| 左 | 文件树三根：`live`（运行时脚本，改完热重载）/ `mods`（编译期 mod）/ `docs`（文档）。只收 `.ntl `.gml `.json `.txt `.md `.ini`，递归深度 ≤6。 |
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

## 与 data.win 的关系

代码工作区只读写 `Neutraled/live`、`Neutraled/mods`、`Neutraled/docs` 下的源文件；
不动打开的 data.win。退出 MER 时如果脚本有未保存改动，会先问一句（Yes/No/Cancel），
和 data.win 的保存确认是两套。

## 已知限制

- 文件树只到 6 层、只认上面那几种扩展名；`live` 之外的临时文件不会出现。
- 超过 20 万字符的文件不上色（避免卡顿），仍可正常编辑。
- MER 最小窗口宽度（1080）下工具栏按钮会被挤，建议保持默认 1520 宽。

## 两个容易踩的实现坑（改这块代码前先看）

1. **上色会让 RichTextBox 触发 `TextChanged`**：`Highlight()` 里的 `SelectionColor` / `SelectionFont`
   赋值会被控件当成内容变化。若不屏蔽，打开文件立刻被判为「未保存的改动」，而且
   `TextChanged → 定时器 → Highlight → TextChanged` 会自激。现在用 `_painting` 旗标在
   `Highlight()` 全程置位，`TextChanged` 里看到它就 `return`。
2. **`WM_SETREDRAW` 关掉再打开后不一定自己重画**：表现为「有行号、没文字」（行数对，字看不见），
   点一下编辑器或 `Ctrl+A` 才出来。修法是在恢复重绘后显式 `_box.Invalidate()`。
   这两条都是 1.2.1 收尾时真机验出来的。
