# Neutraled Agent 协议

> 让外部程序（脚本、另一个 AI、测试框架）在**不截图、不接键盘鼠标**的前提下驱动 DELTARUNE。
> 实现：`Neutraled/api/ntl_agent_*.gml`（游戏侧）+ `Neutraled/tools/agentctl.py`（客户端参考实现）。

## 1. 设计目标

| 目标 | 做法 |
|---|---|
| **免截图** | 结构化状态 `state.json`（玩家/队伍/房间/对话/flag 全表），不依赖 OCR |
| **确定的输入** | 虚拟键表 + 构建期 guard 注入，绕开 OS 层按键注入（GameMaker 逐帧边沿检测会漏） |
| **独占** | 开启后吞掉所有真实按键，人按不到游戏里；F12 交还 + 心跳超时自动解除 |
| **可恢复** | 所有通信都是文件，进程崩了只丢当前批次 |
| **零 mod 修改** | 纯运行时（agent tick 挂在 `Step_1` 最前面） |

## 2. 文件协议

所有文件在 **`<game_root>/Neutraled/agent/`**（`program_directory` 下，不是存档区）。

| 文件 | 方向 | 说明 |
|---|---|---|
| `mode.flag` | 客户端 → 游戏 | 存在 = Agent 模式开启（默认独占） |
| `heartbeat.txt` | 客户端 → 游戏 | 每 30 秒内改一次内容；**30 秒未变 = 自动解除独占** |
| `inbox.txt` | 客户端 → 游戏 | `#<seq>` 头 + 每行一条命令；seq 必须**单调递增** |
| `outbox.ndjson` | 游戏 → 客户端 | 每行一条 `{"seq","i","cmd","out"}`，out 是命令输出（可多行） |
| `state.json` | 游戏 → 客户端 | 每 60 帧覆写一次的单行 JSON |
| `state.stamp` | 游戏 → 客户端 | 每次写 state 时更新 mtime（**判断游戏是否还活着**） |
| `event.log` | 游戏 → 客户端 | on/off/f12/心跳超时/consume 记录（追加） |
| `instances.json` | 游戏 → 客户端 | `instances` 命令的输出 |
| `rooms.json` | 游戏 → 客户端 | `rooms` 命令的输出 |

**编码**：inbox 用 **ASCII**（中文命令会被转义？不 —— 命令本身建议 ASCII，参数里的中文由 GML 内部处理）；state.json 里的非 ASCII 一律 **`\uXXXX`**（GML 的 `file_text_write_string` 按 GBK 落盘，直接写中文会乱码）。

## 3. 命令

通过 `inbox.txt` 发送，一行一条。**未列在前 5 条的都是控制台命令的转发**。

### 3.1 Agent 专用

| 命令 | 作用 | 输出 |
|---|---|---|
| `state` | 立即写一次 `state.json` | `[agent] state written` |
| `snapshot` | 同 `state` | 同上 |
| `agent off` | 关闭 agent 模式（删 mode.flag） | `[agent] off` |
| `input down <键>` | 按住（直到 up 或 tap 到期） | `[input] down z (vk 90)` |
| `input up <键>` | 松开 | 同上 |
| `input tap <键> [帧数]` | 点一下（默认 8 帧 ≈ 133ms） | 同上 |
| `input repeat <键> [帧数]` | 自动连按（每 4–8 帧一个边沿，窗口外自动停） | `[input] repeat z (...) ` |
| `input advance <键> [次数] [周期帧]` | 批量连按（主循环里每 period 帧造一次 down+press 边沿，实测受打字机动画限制不提速） | `[input] advance z x40 (周期 15 帧)` |
| `probe <键>` | 诊断：虚拟键/真实键状态 + guard 调用计数 | 见下 |
| `skip [帧数]` / `skip off` | 「跳过剧情」：自动连按 Z 走完整段过场（默认 1800 帧上限，连续 3 秒无变化自动停）。**注意原版就有「按住 C / Ctrl 快进」**，二者互补，见 §10 | `[skip] 开始跳过剧情…` |
| `shot <名字>` | 截图（`ntl_screenshot`） | `[shot] <名字>` |
| `instances` | 列举当前房间全部实例 → `instances.json` | `[instances] N` |
| `rooms` | 枚举全部房间 → `rooms.json` | `[rooms] N` |
| `tp <x> <y>` | 传送玩家 | `[tp] -> x,y` |

**键名**（`ntl_agent_vk`）：`up/down/left/right/enter/esc/space/tab/shift/ctrl/alt/backspace/delete/home/end/pageup/pagedown/f1..f12/z/x/c/...`（单字母/单数字）+ 十进制 vk 码。

### 3.2 控制台命令（转发）

`warp <room> [raw]` / `snap [存档名|load 名|list|auto on|off|status]` / `setflag <id> <值>` / `pause` / `resume` / `step <n>` / `speed <倍率>` / `eval <expr>` / `exec <Lua 语句>` / `skipstory [帧数]` / `give ...` / `help` 等 66 条内置命令（游戏内 `help` 可列全）。

**`warp` 默认不是裸跳转**：它会先按目标房间号找剧情快照并应用（`plot` / `flag` 全表 / 队伍 / 物品），输出「已应用该房间的剧情快照」或「没有该房间的剧情快照」。`warp <room> raw` 才是旧的纯 `room_goto`。快照由 `snap` 命令与自动采集维护，见 §11。

**`gml.arr_set` 改不到全局数组**（2026-11-17 实测）：Lua 桥传参是**数组副本**，`gml.arr_set(gml.get_global("flag"), 900, 5)` 返回 1 但 `global.flag[900]` 仍是 0。要写全局数组元素用 `gml.set_global_elem("flag", 900, 5)`（从全局取真引用）或直接 `setflag 900 5`。

**`eval` / `exec` 是「静态数据没有运行时决策」的官方补丁**：Lua 桥暴露 `gml.*`（`get_global`/`set_global`/`var_get`/`var_set`/`inst_first`/`inst_count`/`call` …），`eval` 求表达式、`exec` 跑任意语句块，**输出会正常回传**（曾经误以为 exec 只回一行，实测不是）。

## 4. 客户端

### 4.1 Python（推荐）

```python
import sys; sys.path.insert(0, r"<game>/Neutraled/tools")
from agentctl import Agent

a = Agent(timeout=8.0)     # 自动定位游戏根（DELTARUNE_DIR 环境变量可覆盖）
a.ensure()                 # 建 mode.flag（进入 agent 模式，默认独占）
print(a.state()["room"])   # 读结构化状态
a.send("warp room_krisroom")
a.send("input", "tap", "z")
print(a.send("setflag", "200", "1"))
a.heartbeat()              # 长任务每隔 <30s 必须调一次
a.release()                # 退出 agent 模式
```

命令行：
```
python agentctl.py state
python agentctl.py send "warp room_krisroom"
python agentctl.py watch 10
```

### 4.2 协议要点（自己实现客户端时）

1. **seq 必须跨进程单调**：游戏侧只执行 `seq > global.ntl_agent_in_seq` 的批次。参考实现用**毫秒时间戳**做基准。
2. **只读新增的 outbox 记录**：记下文件 size 作为游标，避免重复消费历史记录。
3. **心跳**：`send()` 内部会自动 heartbeat；长任务里要自己调。
4. **等 state.stamp 的 mtime 增长** 判断游戏是否响应（不要只看 state.json 内容）。
5. **文件写失败不抛异常**（GML runtime 特性）—— 写完后回读校验。

## 5. 独占模式

- **开启**（`mode.flag` 存在 + `heartbeat` 新鲜）：四个 guard（`ntl_kb_guard_pressed/check/direct/released`）**吞掉所有真实按键**，只认虚拟键表
- **F12**：玩家随时按 F12 交还控制（边沿检测，日志记 `f12 -> exclusive=0`）
- **心跳超时**：30 秒没收到心跳 → 自动 `exclusive=0`（防止 AI 挂了锁死玩家）
- **`global.ntl_console_open`**：控制台打开时 guard 恒返回 false（原有行为，优先于 agent）

## 6. 状态快照字段

```json
{
  "frame": 12345, "boot": 314159265, "scope": "chapter1",
  "room": "room_krisroom", "roomIdx": 2, "roomW": 320, "roomH": 240,
  "instances": 41, "paused": 0, "exclusive": 1, "fps": 60,
  "player": {"x": 200, "y": 180, "obj": "obj_mainchara"},
  "party": [{"id": 0, "hp": 90, "maxhp": 90}],
  "charSlots": [0, 1, 2], "items": [{"slot": 0, "id": 1}],
  "weapons": [1, 2], "armors": [5],
  "msg": ["* KRIS！/", "..."], "choice": ["是", "否"],
  "flagLen": 9999, "flags": [0, 0, 1, ...],
  "chapter": 1, "darkzone": 0, "plot": 0, "name": "KRIS",
  "monsters": [1, 1, 0]
}
```

**注意**：
- `flags` 是**全表**（ch1 9999 项，可能很大）—— 只要某几个 flag 时用 `ntl_console_exec` 的 `state flags <id>`
- `party[].id` 是 **char id**（0..4），不是槽位
- `msg`/`choice` 是**当前显示槽**（`global.msg[]`/`global.choicemsg[]`），不是对话历史

## 7. 性能

| 操作 | 耗时 |
|---|---|
| `state`（写 20KB JSON） | ~5-10 ms |
| `input tap` | 8 帧（≈133ms @60fps）|
| `warp` | 0.2-0.6 s（含场景加载）|
| `instances`（200 实例） | ~10 ms |
| `rooms`（8000 次 room_exists） | <1 ms |
| 每帧 tick 开销（无命令时） | <0.1 ms |

## 8. 已知限制

1. ~~**`step` 不前进**~~ —— **误判，已撤回（2026-11-17 实测定案）**：`pause` → `step 120` → `resume`，用原版对象的帧计数器 `obj_writer.siner` 实测：**+135 帧**；不 step 的对照只 **+15 帧**（其中 ~3 帧是命令往返延迟），差值 ≈120 与 `step 120` 完全吻合 ⇒ **`step n` 真的推进 n 帧**（实现是两阶段：奇数帧 `instance_activate_all()`，偶数帧消耗预算，预算归零再 `instance_deactivate_all(true)`，所以需要 n+1 个真实帧）。旧测法看的是 `ntl_frames`，而它由 `obj_ntl_core` 自己累加、`instance_deactivate_all(true)` 保留调用者 ⇒ **冻结期间照样涨**，不能当指标；截图 md5 同样不可靠（`Draw` 也随实例一起冻结）。
    **另一个坑**：`pause` 之后原版实例被 deactivate，`eval gml.inst_first("obj_writer")` 返回 noone、`var_get` 报错 ⇒ 冻结期间**读不到原版对象**（只能读全局量与 `obj_ntl_core` 自己）。要测就要在 `resume` 之后读，或比较 pause 前 / resume 后的差值。`pause` 期间控制台本身仍可用（这是设计）。
2. **`speed` 只能降频，升频被 vsync 钳制**（2026-11-17 实测修正）：`speed 0.5` → `game_get_speed` 真的变 30 并保持；`speed 2`（报 120）之后仍是 60 —— 显示器 60Hz + vsync 上限，不是代码问题。现在 `speed` 会把目标值记进 `global.ntl_speed_target`，由 `ntl_console_power_tick` **每帧压回去**（否则会被别处改回原值），`speed 1` 清除。
3. **`warp` 不是万能**：8 个 ch1 房间会 Code Error（依赖正常流程初始化的变量）。`warp` 本身只做 `room_goto`、**不重放任何剧情初始化**，所以跳进去的房间常常「能看不能玩」。**现已缓解（2026-11-17，见 §11）**：进过的房间会自动存「剧情快照」（`plot`/`darkzone`/`flag` 全表/队伍/道具槽），`warp` 时先回放再跳 ⇒ 走过的房间能正确恢复；**没走过的房间仍无快照**，只能裸跳（`warp <room> raw`）。静态反推不可行（§11.2 已试过）。
4. **`file_text_write_string` 按 GBK 落盘** ⇒ state.json 里非 ASCII 必须转义
5. **`file_size` 在 obj_ntl_core 的 Step 上下文不可用**（同名脚本屏蔽内置函数）⇒ 用回读校验
6. **`instance_id` 转字符串是 `"ref 100030"`** ⇒ 输出实例列表用循环下标
7. **root 进程的 autorun.console 不执行**（历史限制）
8. **重启后不会重放旧命令**（2026-11-15 修）：`ntl_agent_tick.gml` 开启 agent 时把 `inbox_last` 初始化为**当前 inbox 内容**，只有后续新增才执行。修复前的版本会在崩溃重启后立刻重放上次残留的 `warp`，导致**永久起不来**（进程在、`state.stamp` 不动、窗口是 Code Error）。客户端 `ensure()` 也会清空 inbox 做双保险。
9. **崩溃续跑可行**（依赖第 8 条）：实测 ch3/ch4/ch5 分别有 11/12/8 次 warp 崩溃，重启后都能继续，五章主线序列 882 房间跑满 801 个严格可达（90.8%）。
10. **`btn tap` 不要用**（2026-11-17 实测）：它直接写 `global.input_pressed[]`，而 `obj_time` 的 `Step_1`（depth -9999）**每帧先用 keyboard_check 重建这三张表**，写入时机不对就被清掉。**一律用 `input down/up/tap`（虚拟键层）** —— 它经 `ntl_kb_guard_*` 注入，由 obj_time 自己重建，实测 100% 生效。
11. ~~root 章节选择器只能用真实键盘~~ —— **已修（2026-11-17）**：选择器读键走 `api/ntl_key_fire.gml`，里面是**脚本内调用** `keyboard_check_direct`，Injector 的函数重定向只作用于对象事件代码，所以 `ntl_kb_guard_direct` 的注入进不来（当时实测 `ntl_key_fire` 恒 0、`ntl_has_focus()` 却是 1）。修法是让 `ntl_key_fire` **自己查虚拟键表**（`ntl_agent_vk_down`，控制台打开时不放行），于是 root 选择器也能被 agent 全自动操作。
    **实测（2026-11-17，全程无真实按键）**：`input tap down 10` 把红心从 Chapter 1 移到 Chapter 2（截图确认）；`input tap enter 12` 进入选中章节；`input tap z 12` 在存档槽进入游戏（PLACE_MENU → PLACE_CONTACT）。⇒ 从 Steam 启动到进游戏现在可以全自动。
    **注意**：游戏刚启动时 agent 还没接管，此时写进 inbox 的命令会被当作历史跳过（§8 第 8 条的 `inbox_last` 初始化）⇒ 客户端必须**先等到 state.json 的 frame 开始跳动再发命令**（`Agent.ensure()` + 轮询 frame 变化）。
12. **agent 目录在 root / chapter 两个 scope 下不是同一个**：root（章节选择器）跑 GM 文件沙箱，写落到 `%LOCALAPPDATA%\DELTARUNE\Neutraled\agent\`；chapter1..5 写回游戏根。`tools/agentctl.py` 已改成**双目录**（mode.flag / inbox / heartbeat 两处都写，state / outbox / event.log 取 mtime 最新），用它不会失联；自己实现客户端时必须照做，否则会读到 15 分钟前的旧快照。
13. ~~打字机停在最后一个字符（剧情死锁）~~ —— **误判，已撤回**（2026-11-17 复核）：`obj_writer` 的 `Alarm_0` 末尾无条件 `pos += 1`，自然打字时 `pos` 会推到 `length + 1`，`Draw_0` 的 `for (n = 1; n < pos; ...)` 能正常处理到结尾的 `%` 并 `instance_destroy()` / `scr_nextmsg()`，**不会停在 length**。当时看到的 pos 恒等 length 是我手动 `var_set` 强设、又没排 alarm 造成的假象。真正会让对话停住的是：等玩家按 Z（halt=1/2）、等内嵌选项（`\C1`/`\C2`，halt=5）、msg 队列耗尽。
14. **`gml.arr_set` 是改副本，不是改全局**：Lua 桥把数组参数转成副本传进宿主，`arr_set` 改的是副本。写全局数组元素要用 `gml.set_global_elem("flag", 900, 5)` 或 `setflag`。
15. **api 脚本里不要用 `instance_count()`**（2026-11-17 实测）：它在本运行时会抛异常，而 `ntl_console_power_tick` 的 `try { ... } catch (e) { }` 会**静默吞掉**，表现是「命令启动了、状态变量也变了，但功能完全没反应」—— 因为 tick 里异常点之后的代码整段不执行。用 `instance_number(obj_x)` 代替。同类风险：任何可能抛异常的函数都不要放在 tick 的中段，先在脚本里 try/catch 局部化。

16. **长等待必须续心跳**（2026-11-18 实测）：Agent 独占靠 `heartbeat.txt`，游戏 **30 s** 收不到心跳就 `exclusive=0`，
    此后 `input tap` **静默失效**（不报错、命令照收，但按键不注入）。`Agent.send()` 内部会续，但**自己手写的轮询循环必须每轮调 `a.heartbeat()`**
    （`wait_room()` / `relaunch()` 已内建）。现场 `event.log`：`heartbeat timeout 30s -> exclusive=0 @1807`，随后 `input tap enter` 无反应、房间一直停在 `PLACE_MENU`。
17. **崩溃检测看 `state.json` 的 mtime，不要看内容**：撞 Code Error 时整个游戏循环停住，`state.json` 不再刷新但**旧内容还在**，
    `a.state()` 照样返回上一次的房间/帧号 ⇒ 只看内容会把死进程判成活的（本次遍历就这样误判了一轮）。用 `a.is_frozen(2.5)`（比对 mtime），恢复用 `a.relaunch(chapter, slot)`。

18. **`state.json` 里的 `flags` 不是实时的**（2026-11-18 实测）：`setflag 916 0` 命令自己回显 `flag[916] = 0`，
    紧接着 `a.state()` 仍读到 1 —— `state.json` 每秒才整份覆写一次，读到的是上一轮快照。
    要确认「游戏里现在到底是多少」，用 `eval gml.arr_get(gml.get_global("flag"), 916)`（返回 `= 0`）。
    这条坑曾让 B 面开关的验证结论完全反过来：以为是「B 面改了没效果」，其实是 `state` 读到旧值 + 另一条 flag 把 B 面判失败。

## 9. 扩展点（mod 作者）

mod 可以通过 `ntl_agent_input` 之外的方式接入：
- 注册控制台命令：`ntl_console_register("mycmd", ...)` —— 自动出现在 `help` 里，也能被 agent 的 inbox 转发
- 在 `ntl_agent_cmd` 之前拦截：hook `ntl_console_exec`
- 自己的状态：写 `<agent>/<your>.json`（agent 目录已保证存在）

---

## 10. 过文本的两种方式（都面向玩家）

| 方式 | 谁做的 | 行为 | 操作 |
|---|---|---|---|
| **快进** | **原版自带** | 打字机加速 + 每 2 帧自动「按 Z + 按住 X」，每句仍需推进 | 玩家**按住 C 或 Ctrl**；agent 用 `input hold c` / `input down c` |
| **跳过剧情** | Neutraled 新增 | 自动替玩家连按 Z，直到整段过场连续 5 秒没变化才停；遇到内嵌选项（`\C1`/`\C2`）自动停下交给你选 | 控制台 `skipstory [帧数]` / `skipstory off`；agent 用 `skip` / `skip off` |

原版快进的条件是 `global.flag[10] == 1 || scr_debug()`（`obj_writer.gml:194-212`；button3 即 C/Ctrl，见 `scr_controls_default.gml` 的 `input_k[6]=67` / `input_k[9]=17`）。`flag[10]` 在 krisroom 的 `con == 28` 处被置 1 ⇒ 剧情推进到第一章卧室之后自动解锁，之前按住 C 是没反应的。

skipstory 实现：
- `api/ntl_skip_story.gml`：状态机（start/stop/status/tick），指纹 = `room + plot + obj_writer 实例数 + msg[0] 长度 + msgno`；
  「有没有在动」由 `obj_writer.halt`（0/1/2 表示正在打字或等玩家按 Z → 继续按时；5 表示内嵌选项 → 立刻停）+ 指纹变化共同判定，连续 300 帧（5 秒）无变化就停
- `api/ntl_console_power_tick.gml:149`：每帧 `ntl_skip_story("tick")`
- `api/ntl_kb_guard_{check,pressed,direct,released}.gml`：新增 `ntl_skip_on == 1` 分支，让虚拟键在 **agent 未开启**时也生效（否则玩家自己在控制台敲 skipstory 不会有任何反应）
- 注入同时走两条路：虚拟键层 + 直接写 `global.input_pressed[4]`（原因见 §8 第 10 条）

实测（2026-11-17，全部为真机）：
- CONTACT 开场：`skipstory 500` 8 秒内自动按 **42 次 Z**，`global.msg[0]` 连续推进，到帧上限后自动停。
- 存档选择界面：`skipstory 600` 6 秒内 presses 6→46。
- **chapter1 卧室开场对白**：`skipstory 900` 把 `obj_krisroom.con` 从 1 推到 30（全程 55 次确认），`global.plot` 0→1，随后因连续 5 秒无变化自动停 —— `con == 30` 正是原版「等你走出房间」的阶段，属正常终态（这一段没有对白可跳）。

已知限制（skipstory）：`CON == 30` 这类**非对话的等待条件**（等玩家走到某处、等某对象销毁）它跳不过去，只能跳对白与过场文本。

## 11. warp 与剧情初始化：剧情快照（snap）

### 11.1 问题

`warp` 只做 `room_goto()`，**不重放剧情初始化**。房间对象在 `Create` / `Step` 里读 `global.plot` / `global.flag[]`，读到旧值或 0 就空场景、轻则 NPC 不出现、重则 Code Error（ch1 实测 8 个房间）。

### 11.2 为什么不用静态提取

试过从 dump 反推「每个房间该设什么」：解析 305 个 script + 311 个 object 里所有 `global.X = 常量`，再结合 `Neutraled/index/ch1.json` 的 137 个房间对象清单做映射。结果：113 个对象有全局常量赋值、35 个写 `plot`，但**只有 3 个在 `Create_0` 里写 plot 常量，137 个房间只命中 13 个**，且值几乎全是无关分支（例：`obj_npc_facing` 的 `plot = 95` 出现在 `Step` 的某个条件分支里）。⇒ 静态数据里没有「房间 → 剧情状态」这张表。

### 11.3 方案：实机采集 + warp 前回放

正常跑剧情时，**每进入一个新房间自动存一份当时的剧情状态**；之后 `warp` 到该房间时先把这份状态应用上，再 `room_goto` —— 新房间的对象在 `Create` 时读到的就是对的。

| 组件 | 位置 | 作用 |
|---|---|---|
| `ntl_snap` | `api/ntl_snap.gml` | `save` / `load` / `applyroom` / `list` / `auto` / `status` / `tick` |
| 自动采集 | `api/ntl_console_power_tick.gml`（每帧 `ntl_snap("tick")`） | 房间号变化且无快照时自动 `save` |
| warp 应用 | `api/ntl_console_power.gml` 的 `warp` 分支 | 默认先 `applyroom`，`raw` 跳过 |
| 控制台 | `snap` 命令 | 手动存档 / 读档 / 列表 / 开关 / 状态 |

快照内容 = `ntl_agent_state()` 的剧情量：`plot` / `darkzone` / `chapter` / `flag` **全表** / 队伍血量 / 角色槽 / 武器 / 护甲 / 道具槽。**不含**实例位置与过场对象（那些由房间自身 `Create` 重建）。

文件：`<agent>/snap/room_<房间号>.json`（纯 ASCII，中文已转义）。目录跟 agent 目录一样受文件沙箱影响（root scope 落 `%LOCALAPPDATA%`，见 §8 第 12 条）。

### 11.4 限制（如实）

1. **没走过的房间没有快照** ⇒ `warp` 会提示「没有该房间的剧情快照」并仍然跳过去（等于旧的裸跳转，可能空场景/Code Error）。`warp <room> raw` 是显式裸跳转。
2. 快照是**进入该房间那一刻**的状态；同一房间在剧情不同阶段有不同状态时，后采的会覆盖先采的（`snap <自定义名>` 可以保留多个）。
3. 跨章节不通用：快照里有 `chapter` 字段，但 `warp` 只在当前章节内跳房间。
4. 采集依赖「自动采集」开着（默认开）；`snap auto off` 后只能手动 `snap`。
5. **`warp` 默认先应用快照，会把 flag 全表覆盖回快照里的值**（`api/ntl_snap.gml` 的 `applyroom` 对每个 `flag[i]` 做 `setflag`）。所以「先用 `setflag` 造状态、再 `warp`」是错的：状态会被快照还原。造状态之后要 `warp <房间> raw` 跳过快照，或 warp 完成后再补发一次 `setflag`。

### 11.5 实测（2026-11-17）

- 自动采集：进 chapter1 后 `snap/` 自动出现 `room_0.json`（20.5 KB）/ `room_139.json`（PLACE_MENU）/ `room_1.json`（PLACE_CONTACT）。
- 回放：设 `plot=7`、`flag[900]=5`、`flag[42]=1` → `snap room_1` → 全部清零 → `warp PLACE_CONTACT` → 输出「已应用该房间的剧情快照（room 1）」且三个值全部恢复。

### 11.6 warp 后 Code Error 的三类根因（2026-11-17 全章实测）

全章遍历（ch1–ch5 逐房间 `warp`）里出现三种完全不同的崩溃，处理方式也不同：

| # | 根因 | 典型报错 | 能不能修 |
|---|---|---|---|
| 1 | **原版死分支**：代码引用了别的章节才有的房间/资源，正常流程永远走不到 | `Variable obj_savepoint.room_cc_throneroom(...) not set before reading it.`（ch2 有 11 间，含全部存档点） | 不是我们的 bug，也修不了：那是原版 GML 里本来就有的引用。只有在 warp 绕过前置剧情时才会踩到 |
| 2 | **Create 只条件赋值**：对象在 `Create` 里按 `room` / `global.entrance` 分支赋初值，`Step` 第一行就读 | `Variable obj_flowershop_event.con(...) not set before reading it.` | 用剧情快照（§11.3）把 `global.entrance` 等前置补上；没走过该房间就没有快照 |
| 3 | **实例引用失效** | `Unable to find instance for object index -163040246`（ch1 的 `obj_boxpuzzle_event` / `obj_lancerscare2`） | 同上：缺的是前置剧情造成的实例，需要快照或正常流程 |

**「原版死分支」这一类的证据**（可复核）：逐字节对比原版备份与当前产物里 `room_cc_throneroom` / `room_cc_1f` / `obj_savepoint` 的出现次数，**两次完全一致**（ch1 1/1/36、ch2 1/1/50、ch3 1/1/43、ch4 1/1/32、ch5 0/1/35）⇒ 这些跨章房间名在原版 `data.win` 里就有，不是 Neutraled 分章裁切剥掉的。

⇒ 全量遍历时应把第 1 类单列成「needs_story_state（warp 不可达，需前置剧情）」，不要和真正的崩溃混在一起算失败率。

### 11.7 剧情快照跨章污染（2026-11-18 已修）

全章遍历里 ch4 的正式房崩溃率异常（61.9%，21 间里 12 间报 `Variable obj_mainchara.tower_shake_xoffset(...) not set before reading it.`），一度被归成「warp 不可修复」。**实际是 snap 自己的 bug**。

根因链：

1. 快照文件名按 **room 资源索引**平铺命名（`snap/room_<idx>.json`），且 ch1–ch5 共用同一个 `snap/` 目录。同一 idx 在不同章是不同的房间 ⇒ 先跑的章占住文件名，后跑的章既存不下自己的快照（`tick` 里 `if (!file_exists) save`），又会在 warp 时读到别章的。
2. `ntl_snap.gml` 的 load 分支**无条件** `global.chapter = real(_j.chapter)` ⇒ ch4 里 warp 到某个 idx 房间时套用了 ch1/ch2 的快照，`global.chapter` 被改成 1 或 2；随后新房间的 `obj_mainchara` 在 `Create` 里 `if (global.chapter == 4)` 不成立，`tower_shake_xoffset` 从未赋值，`Draw_0`（6 处读取）当场崩。

现场证据：`Neutraled/agent/snap/` 里 279 个快照的 chapter 字段分布 = **chapter1 153 个 + chapter2 126 个，一个 ch4 都没有**；而 `tower_shake_xoffset = 0` 在 `obj_mainchara.gml:90`，缩进 4 空格，位于 `obj_mainchara.gml:81 if (global.chapter == 4)` 块内。

修复（`api/ntl_snap.gml`）：

- 快照目录**按章隔离**：`<agent>/snap/ch<N>/room_<idx>.json`（`_snapChTag` / `_snapRoot`，`save` / `load` / `applyroom` / `list` / `tick` / `dir` 全部改用它）。
- 应用前**章校验**：`_snapCh != _curCh` 时 `return 0` 不应用，并累加 `global.ntl_snap_reject` / `ntl_snap_reject_room` 便于诊断。
- 旧快照已按各自 `chapter` 字段迁移到 `snap/ch1/`（153）与 `snap/ch2/`（126）。

教训：凡是「按资源索引命名、跨章共享目录」的持久化，都必须带章号；凡是「回放状态」都必须先校验它属于当前上下文。

---

## 12. 全自动流程（2026-11-17 实测）

从 Steam 启动到进游戏，**不需要任何真人按键**（`Agent` = `Neutraled/tools/agentctl.py`）：

```python
a = Agent(); a.ensure()              # 双目录写 mode.flag（并清掉上一轮残留命令）
st = a.relaunch(chapter=2, slot=0)   # 杀进程 -> Steam 启动 -> 选章 -> 选槽 -> 进游戏
print(st["room"], st["plot"])        # 例：room_dw_castle_area_2_transformed 205
a.send("skipstory 900")              # 跳过剧情：自动连按 Z，5 秒无变化自动停 / 遇内嵌选项停
```

实测记录（2026-11-18）：

| 场景 | 调用 | 结果 |
|---|---|---|
| 游戏已崩（Code Error 弹窗） | `a.is_frozen(2.5)` | `True`（state.json 已 78 s 未更新） |
| 崩溃后重进 | `a.relaunch(chapter=2, slot=0)` | 111 s：杀进程 + Steam 启动 + 章节选择 + 存档槽 + 进游戏 |
| 已在存档界面 | `a.relaunch(chapter=2, slot=0, restart=False)` | **15.5 s** 进游戏（`PLACE_MENU` → `room_dw_castle_area_2_transformed`） |
| 章节选择器移动光标 | `input tap down 10` | 红心 Chapter 1 → Chapter 2（截图确认） |
| 跳过开场对白 | `skipstory 900` | `obj_krisroom.con` 1→30，55 次确认，plot 0→1 |

**心跳坑（重要）**：Agent 独占靠 `heartbeat.txt` 续命，游戏 30 s 没看到心跳就自动 `exclusive=0`，
此后 `input tap` **静默失效**。`send()` 内部会续，但**自己手写的等待循环必须每轮调 `a.heartbeat()`**
（`wait_room()` / `relaunch()` 已内部续心跳）。现场证据：`event.log` 里
`heartbeat timeout 30s -> exclusive=0 @1807`，紧接着 `input tap enter` 毫无反应、`room` 一直停在 `PLACE_MENU`。

**崩溃检测必须看 mtime，不能看内容**：游戏撞 Code Error 时整个游戏循环停住，
`state.json` 不再刷新但**旧内容还在**，`a.state()` 照样返回上一次的房间/帧号 ——
只看 `state()` 会把死进程当成活的（本机的 133 间遍历脚本就是这样误判了一轮）。

---

生成时间：2026-11-18 16:20（§12 与 §8 第 16/17 条为 agentctl 自动重启/心跳/mtime 检测落地后重写；此前：§11.7 快照跨章污染修复；§3.1/§3.2/§8 第 10-15 条/§10/§11 为 agent 实机验证补充；§8 第 11 条已修、第 13 条已撤回、第 1/2 条按复核修订；§11.4 第 5 条与 §11.6 为全章遍历后补充）
