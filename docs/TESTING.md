# Neutraled 自动化测试（TESTING）

> 本文只讲「怎么测」：三种入口、按键注入的可靠做法、已知坑，以及与 fulltest 套件的关系。
> 功能清单与最近一次全量结果见 `PROJECT.md`；逐项 CLI 开关见 `CLI_REFERENCE.md`；控制台命令见 `CONSOLE.md`。
> 实测环境：Windows + Windows PowerShell 5.1，2026-11-11，DELTARUNE 第一章。

## 一、三种测试入口

| 入口 | 代表命令 | 覆盖 | 何时用 |
|---|---|---|---|
| CLI 自检 | `ntl-gui.exe --selftest` / `--lint` / `--verify --chapter chapter1` / `--content-check all` | 部署注入结果、静态规则、文本 × 字体覆盖 | 每次改完 builder / api / 字体，先跑这一层 |
| PowerShell 套件 | `_test/fulltest-static.ps1` / `fulltest-game.ps1` / `fulltest-external.ps1` | 静态全量、逐章真机启动、外部章节 | 发版前、大改后 |
| 真实游玩 / 按键注入 | `_test/autotest.ps1` | 单步按键、控制台输入、截图 | 复现具体交互 bug、人工或 AI 试玩 |
| MER 自测 | `mapedit mapedit-test <原版 data.win> <临时目录> [--filter <组> | --list-groups]` | MER 编辑器的写盘守卫 / 瓦片 / 批处理 / 引用扫描 / 分类器等 20 组断言（当前基线 854 PASS） | 改 `mapedit/src/ntl-mapedit/` 后必跑；定位失败用 `--filter` 单跑一组 |

这些入口不互斥：CLI 自检回答「部署对不对」，fulltest 回答「整套流程还绿不绿」，MER 自测回答「编辑器改动的行为有没有退化」，autotest 回答「这一步按键为什么没反应」。

常用跑法：

```powershell
& .\gui\bin\Release\net9.0-windows\ntl-gui.exe --lint          # --doctor / --smoke 也属这一层
powershell -ExecutionPolicy Bypass -File _test\fulltest-static.ps1
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action focus

# MER 自测（20 组，约 17 s；输出重定向后数 PASS 行，别只看退出码）
$env:DOTNET_ROOT='C:\Users\doge_e\.dotnet'
dotnet .\gui\bin\Release\net9.0-windows\ntl-gui.dll mapedit mapedit-test `
  "C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\chapter1_windows\data.win" `
  C:\Users\doge_e\Desktop\aiwork\out\Neutraled2\mer-test
# 组清单 / 只跑一组：
#   ... mapedit mapedit-test --list-groups
#   ... mapedit mapedit-test <src> <wd> --filter tiles-place
```

> `--selftest` 是端到端自测，可能会启动游戏；只想离线校验时加 `--no-launch`。

## 二、合成按键注入：实测结论与原理

### 2.1 旧结论作废

旧结论「合成按键无法驱动 DELTARUNE 的文本输入」是**错的**，不要再据此放弃自动化。2026-11-11 实测：带扫描码并按住的 `keybd_event` 可以完整走完第一章角色创建——头部 / 身体 / 腿部选择、问答、以及两处命名网格。

真正的问题不是「不能注入」，而是「大多数发法太短、且没带扫描码」：dsh-pilot 的瞬时 key 动作命中率只有 **20%–50%**，方向键导航经常「按了没动」，只能靠连发加截图校正。

### 2.2 GameMaker 是逐帧轮询，不是事件驱动

- DELTARUNE 在 step 里读取键盘状态，一次持续几毫秒的 tap 很容易落在两次采样之间，直接丢失。
- 两条硬性要求，缺一不可：
  1. **真实扫描码**：`keybd_event(vk, (byte)MapVirtualKeyW(vk, 0), 0, …)`。`bScan=0` 的合成键会被 SDL / LÖVE 窗口**直接忽略**，症状是「焦点已抢到、`focused=True`，按键毫无反应」。
  2. **按住约 90 ms**：足够跨过多个 step（30 fps 约 2–3 个、60 fps 约 5 个）；松键后再等约 30 ms，让按键状态回落。
- 两条叠加后按键「每次生效」，不再靠重试堆概率。`_test/autotest.ps1` 的 `Tap()` 就是这两条的实现，`-HoldMs` 默认 90。

### 2.3 焦点必须自己抢：AttachThreadInput + ALT

后台进程直接调用 `SetForegroundWindow` 会被 Windows **静默拒绝**——返回值不可靠、窗口仍在后面，此时所有按键都打给了别的窗口。可靠顺序（`autotest.ps1` 的 `Focus()` 已实现）：

1. 取目标窗口所属线程 id，`AttachThreadInput(当前线程, 目标线程, true)` 绑定输入队列；
2. **轻敲一次 ALT**（keydown + keyup），让系统认为本线程刚收到用户输入，前台锁才放行；
3. `BringWindowToTop` → `SetForegroundWindow` → `SetFocus`；
4. `AttachThreadInput(…, false)` 解绑；
5. 只认 `GetForegroundWindow() == 目标 hwnd`，最多 6 轮、每轮 250 ms 重试；窗口最小化时先 `ShowWindow(SW_RESTORE)`。

不要用 `SetForegroundWindow` 的返回值判断成功，只认 `GetForegroundWindow()`。

### 2.4 怎么确认按键真的送到了

- 先单独跑聚焦：`-Action focus` 打印 `focus: True pid=<pid> hwnd=<hwnd> title=DELTARUNE`。标题随章节 / 语言可能不同，但 `focus: True` 且 pid 是你想操作的那个进程才算过。
- `focus: False` 或 pid 不对 → **不要继续发键**，先解决焦点（手动点一下窗口、关掉多余实例）。
- 发完键用 `-Shot` 截图核对画面：控制台有没有打开、输入行有没有字、光标停在哪个选项上。

### 2.5 边界：哪些输入仍然不可达

- 文本输入走 `keyboard_string` / 窗口消息队列的路径，合成事件在部分情况下到不了；能稳定生效的是 `keyboard_check_direct` 这类按键判定。
- 控制台输入优先 `-Action text`（`VkKeyScanW` 逐字符，自动处理 shift）。它只覆盖 **ASCII**：中文、全角字符会被跳过。
- `-Action text` 仍失败时：退回「逐键 `-Keys` + 截图」，或用控制台的 `run` / `autorun` 执行命令脚本，绕开逐字符输入。

## 三、`_test/autotest.ps1` 用法

脚本是 PS 5.1 兼容的**纯 ASCII** 文件，改它时保持这条约束（原因见第四节）。

### 3.1 参数

| 参数 | 默认 | 说明 |
|---|---|---|
| `-Action` | `keys` | `keys` / `text` / `shot` / `focus` / `combo` |
| `-Keys` | 空 | 空格分隔的键名：`f1`–`f5`、`a`–`z`、`0`–`9`、`enter` `esc` `space` `tab` `backspace`、`up` `down` `left` `right`、`shift` `ctrl` `alt`；`combo` 时取前两个词（修饰键 + 键） |
| `-Actions` | 空 | 逗号分隔的 `键:延迟毫秒`，如 `"f2:1000,z:200"`；仅 `keys` 用，且 `-Keys` 优先 |
| `-Text` | 空 | `text` 模式要逐字符输入的 ASCII 文本 |
| `-Shot` | 空 | 截图路径（PNG，主屏全屏）；任何模式下给了值都会在动作后截图 |
| `-WaitBefore` | 600 | 聚焦成功后、发键前的等待毫秒 |
| `-HoldMs` | 90 | 每个键按住毫秒（扫描码 + 90 ms 是可靠性的关键） |
| `-KeyDelay` | 150 | 键与键之间的间隔毫秒 |
| `-NoImeSwitch` | 关 | 跳过发键前的 Ctrl+Space 切英文 |
| `-ProcessName` | `DELTARUNE` | 目标进程名 |

执行顺序固定：找窗口 → 聚焦 → `-WaitBefore` → 切输入法（除非 `-NoImeSwitch`）→ 动作 → 截图。找不到游戏进程时（`shot` 除外）直接以退出码 1 结束。

> `-Text` 是**字符串参数**，不是开关：写 `-Action text -Text "warp room_krisroom"`；只写 `-Text` 会被当成缺值。

### 3.2 常用示例

```powershell
# 只确认能不能抢到焦点
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action focus

# F2 打开 Neutraled 控制台并截图
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "f2" -WaitBefore 1500 -Shot _test\f2.png

# 控制台里输入命令（逐字符），再回车
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action text -Text "warp room_krisroom" -Shot _test\warp1.png
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "enter" -Shot _test\warp2.png

# 组合键：Ctrl+↑（fulltest-game 的控制台交互也会用到）
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action combo -Keys "ctrl up"

# 方向键导航：连发 + 每步截图核对
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Action keys -Keys "down down down" -KeyDelay 220 -Shot _test\nav1.png

# 带每键停顿的序列：开控制台，输入 cmds，回车
powershell -ExecutionPolicy Bypass -File _test\autotest.ps1 -Actions "f2:1500,c:150,m:150,d:150,s:150,enter:3000" -Shot _test\cmds.png
```

### 3.3 典型场景

- **F2 开控制台**：`-Keys "f2"`，`-WaitBefore` 给 1500 左右等章节加载完；用 `-Shot` 确认控制台真的出现，再继续输入。
- **控制台输入**：`-Action text -Text "warp room_krisroom"`，随后单独发 `enter`。录制 / 回放用的是 `macro start|stop|play`（没有 `record` 命令）；想慢放观察可用 `speed 0.5`。
- **方向键导航**：菜单与角色创建对单次 tap 不敏感，用 `down down` 连发、`-KeyDelay` 拉到 200 ms 以上，每步截图确认光标位置再决定下一次按什么。这也是「AI 试玩」的基本循环：**按键 → 截图 → 读画面 → 下一步**。

## 四、已知坑

| 坑 | 现象 | 处理 |
|---|---|---|
| PS 5.1 读无 BOM 的 UTF-8 | 中文注释导致解析错位、`param` 块报错 | `.ps1` 保持**纯 ASCII**；中文只放 `.md`；确需匹配 CJK 用 .NET 正则 `\uXXXX` |
| 多 DELTARUNE 进程 | 按键打到另一个窗口 | 脚本优先选「当前前台」的进程，其次第一个有窗口的；先手动点一下目标窗口，或关掉多余实例 |
| 输入法 | 中文 IME 吃掉首字母、`space` 变成候选词 | 默认会发 Ctrl+Space 切英文；若该热键被别的软件占用，加 `-NoImeSwitch` 并手动确认输入法状态 |
| 窗口最小化 / 被遮挡 | 焦点抢不到、截图是别的画面 | 脚本会 `ShowWindow` 还原；仍失败就手动点窗口再跑 |
| 多显示器 | 截图里没有游戏 | `-Shot` 只截主屏；把游戏放主屏 |
| 权限不一致 | 管理员启动的游戏收不到普通权限脚本的键 | 用与游戏相同权限的终端运行脚本（UIPI 会拦低权限 → 高权限窗口） |
| `-Keys` 不能输入空格 | `-Keys "warp room"` 被拆成两个键名，输出 `skip unknown key` | 文本一律走 `-Action text`；`-Keys` 只放键名 |
| 前台被其它窗口抢走 | **游戏看起来对按键毫无反应**，实际按键进了浏览器 / 编辑器；截图里能看到别的窗口在动（如地址栏出现字） | 脚本（v1.1.1 起）每次按键前校验 `GetForegroundWindow()` 是否属于游戏进程，不属于就重新聚焦并打印 `[warn]`。看到 `[warn] STILL not foreground` 说明抢焦点的一方压不住，先手动关掉/最小化它再跑 |
| 命名 / 文字输入界面 | 方向键与 Enter 时灵时不灵，名字被清空后无法确认 | 一句话：**先 `-Action focus` 再单步按、每步截图**。名字必须非空（先在字母格按 Enter 写一个字母，再移动到「决定」）；确认键与焦点强相关，丢焦点时的表现和产品 bug 无法区分——所以要先排除焦点 |

## 五、与 fulltest 套件的关系

| 脚本 | 启动游戏 | 做什么 | 代价 |
|---|---|---|---|
| `fulltest-static.ps1` | 否 | 构建 / lint / doctor / smoke / 冲突 / 部署全目标 / 逐章 verify / 内容级 / 缓存 / 导入幂等 / 打包 / 沙箱安装往返 / selftest / 只读取证 / 字体 / CLI 守卫 | 几分钟，无需独占 |
| `fulltest-game.ps1` | 是 | 逐章启动（`-BootWait` 默认 62 s）+ 截图 + 日志断言（章节推断、无 Code Error）+ 控制台交互（F2 / 输入 / Enter / Ctrl+↑ / Esc） | 需独占游戏，最重 |
| `fulltest-external.ps1` | 是 | Kristal / 冰封帷幕：守候进程、控制台注入、选外部章节、焦点、F2、输入隔离、回程 | 需独占，且外部章节已安装 |

- `fulltest-game.ps1` 依赖更重的启动 / 截图逻辑（固定等待、按章节批量走），改动成本高；`autotest.ps1` 是轻量单步工具，适合定位「某一步为什么没反应」，也适合人工 / AI 试玩。
- 推荐顺序：改完 → `--lint` / `fulltest-static` → `autotest` 单点复现与验证 → 发版前 `fulltest-game`（涉及外部章节再加 `fulltest-external`）。
- 产物：fulltest 写 `*-results.json`（如 `game-results.json`）+ `evidence/` 截图 + `logs/`；autotest 只写你通过 `-Shot` 指定的 PNG，截图按需清理。

## 六、失败时的排查顺序

0. **先证明按键真的到了游戏**：跑 `-Action keys -Keys "f2"` 开控制台（或任何能立刻看出变化的键），能开 = 输入链路 OK，问题在游戏行为；开不了 = 先查焦点（见下一条）与 `[warn]` 输出。
1. `-Action focus` 看 `focus:` 行：`False` 或 pid 不对，先解决焦点，别往下试。
2. 看 `-Shot` 截图：控制台开了吗？输入行有字吗？光标停在哪一项？
3. 查 `%LOCALAPPDATA%\DELTARUNE\Neutraled\dr-api.log`：注入失败、控制台命令报错都在这里。
4. 仍无头绪就退回 `--verify` / `fulltest-static`，先排除部署本身的问题，再怀疑按键注入。
