# Runtime Bridge 现状调查（EXISTING-STATE）

- **状态**：`Proposed — Not Approved — Not Frozen`
- **基线提交**：`8c9aca443d239e6017cd280d48a5ae1dff8bd869`（简写 `8c9aca4`，`origin/main`）
- **调查日期**：2026-12-07
- **工作流**：P5-T169-PREP（Runtime Bridge 前期架构准备）。本文只做调查与记录，**不实现**、**不冻结**、**不批准**任何方案。
- **来源分级**：`[源码实测]` = 直接阅读基线源码可验证；`[文档声明]` = 仅见于仓库文档、未与源码逐行对齐；`[推断]` = 由源码行为推导、未动态验证。表格与清单中未标记者为 `[源码实测]`。
- **占位约定**：`<repo>` = 仓库根；`<game_root>` = DELTARUNE 安装根（游戏侧 `program_directory`）；`<worktree>` = 任一检出目录。本文不记录本机用户名、临时目录或安装路径。

---

## 0. 阅读须知

1. 本文是**现状快照**，不是设计。设计候选见同目录 `BOUNDARIES.md`；依赖与待裁定项见 `DEPENDENCIES.md`；验收需求见 `VALIDATION-PLAN.md`。
2. 行号对应基线提交。行号会随后续提交漂移，检索时应优先按**符号名**（函数/常量/文件）定位。
3. 仓库文档与源码存在已知偏差（见 §13）。**凡涉及协议与行为，一律以源码为准**；文档只作为"意图证据"。
4. 本调查为静态调查：未启动游戏、未抓包、未做动态注入验证。凡需要运行期确认的结论均标 `[推断]`。

---

## 1. 调查方法与证据口径

| 项 | 内容 |
|---|---|
| 代码范围 | `builder/`、`gui/`、`studio/`、`mapedit/`、`api/`、`sdk/`、`tools/`、`scripts/`、`web/`、`live/`、`kristal/`、`agentmode/`、`docs/`、根脚本 |
| 规模 | `builder/` 122 个 `.cs`；`gui/` 10 个；`studio/` 6 个；`api/` **409** 个 `.gml`（其中 `ntl_agent_*` 25、`ntl_console_*` 44、`ntl_lua_*` 87、`ntl_kb_guard_*` 5）；`docs/` 50 个 `.md`；`sdk/` 1 个契约文件 + 2 个示例 |
| 构建入口 | 7 个 `.csproj`（见 §2）。无 `sln` 检出 |
| 检索方式 | 按组件全量 grep 进程启动、CLI 参数、stdout/stderr、退出码、文件协议、网络/IPC、锁、版本字段；命中后再逐行读取上下文确认 |
| 未做 | 动态运行、网络抓包、内存读取、CI 执行、长时间稳定性观察 |
| 主要局限 | ① 游戏侧行为以 GML 源码推断（未运行验证）；② 部分文件名/行号来自多轮检索，个别处标注为模式匹配；③ `reports/` 为 gitignored 本地产物，仅作旁证、不属于基线树 |

---

## 2. 系统构成与构建拓扑

**关键事实：整个产品只有一个可执行文件 `ntl-gui.exe`。** `builder` 自 v1.1.0 起改为库（`builder/Neutraled.Builder.csproj:6` `<OutputType>Library</OutputType>`，:4-5 注释"builder 不再产出独立 exe —— 它被 gui 引用成库，统一由 ntl-gui.exe 分派"）。所谓"builder 进程"实际是 `ntl-gui.exe` 的又一次启动形态。

| 产物 / 项目 | 类型 | TFM | 程序集名 | 角色 |
|---|---|---|---|---|
| `builder/Neutraled.Builder.csproj` | Library | `net9.0` | `ntl-builder` | 核心库：部署、注入、Mod、缓存、CLI 主体、Web UI、守候进程 |
| `gui/Neutraled.Gui.csproj` | Exe | `net9.0-windows` | `ntl-gui` | **唯一用户入口**：参数分派器 + WinForms 主界面 + `--headless` |
| `studio/Neutraled.Studio.csproj` | Library | `net9.0-windows` | `ntl-studio` | 脚本编辑器 UI（由 `ntl-gui studio` 分派） |
| `mapedit/src/ntl-mapedit/ntl-mapedit.csproj` | Library | `net9.0-windows` | `ntl-mapedit` | 地图/内容编辑器（由 `ntl-gui mapedit` 分派） |
| `sdk/Neutraled.PluginSdk/Neutraled.PluginSdk.csproj` | Library | `net9.0` | `ntl-builder`（**故意与宿主同名**） | 插件契约包；`Contract.cs` 由宿主以 `<Compile Include ... Link>` 源码链接共享 |
| `sdk/samples/SampleClock`、`SampleHello` | Library | — | — | 插件示例 |
| `api/*.gml` | 运行时脚本 | — | — | 注入 `data.win` 的 Neutraled API 兼容层与游戏内运行时（**409 个文件**） |

版本三元组（易混淆，Bridge 必须区分）：`builder` `Version=1.2.1` / `AssemblyVersion=1.0.1.0`（`builder/Neutraled.Builder.csproj:13-14`，注释 :11-12 说明插件 DLL 是编译期引用，改 AssemblyVersion 会动程序集绑定）；`gui`/`studio`/`mapedit` 均 `Version=1.2.1` / `AssemblyVersion=1.2.0.0`；`sdk` `Version=1.0.1` / `AssemblyVersion=1.0.1.0`。

`ntl-gui.exe` 的分派形态（`gui/Program.cs:49` `Main`）：

| 参数形态 | 去向 | 位置 |
|---|---|---|
| 无参 / `--gui` | `MainForm`（WinForms） | `gui/Program.cs:124-130` |
| `--headless <sub>` | `Headless.Run` | :118-119 |
| `mapedit` / `mer` | `NtlMapEdit.Program.Main` | :84-105 |
| `studio` | `Neutraled.Studio.Program.Main` | :106-107 |
| 裸 `data.win` / `chapterN` | 隐式 `--launch` | :110-113 |
| 其它（`--deploy`、`--web`、`--watch-external` …） | `return Neutraled.Builder.Program.Main(args)` | :133 |
| `--watch-external` | 由 GUI 或计划任务以隐藏窗口启动的**常驻守候进程** | `gui/Program.cs:252-271`、`gui/Program.cs:262`；`builder/Program.cs:1482` |

---

## 3. 进程边界图

```text
                          +---------------------------------------------------------------+
                          |  ntl-gui.exe （唯一可执行文件，多种入口形态）                  |
                          |  GUI(MainForm) | studio | mapedit | --headless | CLI | --web   |
                          |  --watch-external （常驻守候进程，隐藏窗口）                    |
                          +----+--------------------------+-------------------+-----------+
       argv / stdout+stderr /  |                          |                   |  HTTP loopback
       exit code（同步、无超时）|                          | 文件 dropbox       |  127.0.0.1:7931(+n)
                               v                          | 与标记文件          |  无认证
                  +----------------------------+          |                   v
                  | 再次启动 ntl-gui.exe        |          |        +-----------------------+
                  |（builder 库形态；并行部署、    |          |        | 浏览器 / 任意本机进程   |
                  |  --deploy-all、自检、工具链） |          |        |（含恶意脚本/网页）      |
                  +----------------------------+          |        +-----------------------+
                                                          v
                    +-------------------------------------------+     +----------------------+
                    |  文件系统（两个根，见 §5）                   |<--->| DELTARUNE.exe        |
                    |  <game_root>/Neutraled/                    |     | （GameMaker 运行时）  |
                    |  <local-app-data>\DELTARUNE\Neutraled\       |     | api/*.gml 注入其中    |
                    +-------------------------------------------+     +----------+-----------+
                               ^              ^                                |
                               |              |                                | 只能写文件、随后自杀式退出
            轮询读 outbox/state |              | 读 launch-request           | （本运行时无启动进程函数）
                               |              | 400ms 轮询                    v
                    +----------+-------+   +--+---------------------+   +----------------------+
                    | agentctl.py      |   | --watch-external 守候  |   | Kristal / 外部引擎   |
                    | agentmode/ntl.py |   | 进程（互斥体单实例）    |   | （LÖVE；由宿主启动）  |
                    | （Python 客户端） |   | 12h 期限、消费即删      |   +----------+-----------+
                    +------------------+   +------------------------+              |
                                                                                   | reload.flag（游戏侧轮询）
                                                                                   v
                                                                           +----------------+
                                                                           | 游戏进程内热重载 |
                                                                           +----------------+
```

**方向性约束（三条，均有多处独立源码注释）**：

1. **游戏不能主动连接任何东西**——本运行时没有启动进程/打开网络的内置函数：`gui/Program.cs:252-255`、`gui/MainForm.cs:1230`、`builder/Program.cs:4091`、`api/ntl_ext_launch.gml:2-7`、`api/ntl_modmenu_deploy.gml:2-3` 各自独立记录同一事实。因此任何"游戏作为客户端"的 Bridge 方案都不可行；游戏侧只能是**文件生产者/消费者**。
2. **宿主侧拉起游戏是 fire-and-forget**：`Process.Start("steam://rungameid/1671210", UseShellExecute=true)`（`builder/Program.cs:4114-4121`），不等待、无句柄、无退出码。
3. **构建期产物单向流入运行时**：`api-registry.json`、`ns-registry.json` 等由 `builder` 写、游戏启动时读（`builder/ApiRegistry.cs:18-115`），无回执。

### 3.1 边界清单

| 边界 | 启动方式 | 传输 | 有应答？ | 超时 | 退出码含义 |
|---|---|---|---|---|---|
| B1 GUI/Studio → builder 形态 | 自身 exe 子进程（`gui/Program.cs:283-303`、`studio/Program.cs:133-149`） | argv + stdout/stderr 行流 + 退出码 | 仅退出码（无请求 id） | **无** | 各命令自定，见 §6 |
| B2 builder → 外部引擎（Kristal） | `Process.Start`（`builder/Program.cs:1581-1586`） | 无管道；仅进程句柄 `HasExited` | 否 | 无（轮询存活） | 不读取 |
| B3 游戏 → 外部启动器 | 游戏写 `launch-request.json` 后 `game_end()` | 文件 dropbox | **否**（消费即删，无回执文件） | 400 ms 轮询；12 h 总期限 | 不适用 |
| B4 守候进程 → 游戏 | 写标记文件 + `ShowWindow` | `external-running.txt`、`external-exited.txt`、窗口消息 | 否 | 无 | 不适用 |
| B5 IDE/Studio → 游戏 | 写 `reload.flag` | 文件（一次性信号） | 否 | 游戏侧每 60 帧轮询；读后删 | 不适用 |
| B6 游戏 → 外部（日志） | 运行期 `ntl_log` | `dr-api.log` 追加 | 否 | 消费方按长度偏移增量读 | 不适用 |
| B7 浏览器 → builder | `HttpListener` | HTTP/1.1 JSON（loopback） | **是**（同步响应） | 无服务端处理超时；客户端可设 | HTTP 状态码，非进程退出码 |
| B8 外部 Python → 游戏 | 客户端写文件 | agent 文件协议（inbox/outbox/state） | **弱应答**：seq 配对，无 ack 帧 | 心跳 30 s；客户端 0.12 s 轮询 | 不适用 |
| B9 宿主 → 计划任务 | `schtasks.exe` | argv + stdout 文本 | 是（20 s 超时后 Kill） | 20 s | `(rc, output)` 元组 |
| B10 mapedit/studio → builder 形态 | 同 B1（另有 `dotnet` 宿主特判） | 同 B1 | 同 B1 | 无 | 仅 0/非 0 |

---

## 4. 通信机制清单（M01–M17）

### 4.1 总表

| ID | 机制 | 方向 | 实现位置 | 确认/回执 | 超时 | 主要缺陷 |
|---|---|---|---|---|---|---|
| M01 | 子进程 stdout/stderr 行流 + 退出码 | 双向（argv↓，行流↑） | `gui/Program.cs:274-304`；`studio/Program.cs:129-150`；`gui/MainForm.cs:1818-1836`；`mapedit/src/ntl-mapedit/CodeWorkspace.cs:1197-1245` | 无（仅退出码） | **无** | stderr 混流；无消息边界；无 request id |
| M02 | JSON-over-stdout（`--json` 白名单） | ↑ | `builder/Program.cs:857-866`；消费方 `gui/ModInstallBridge.cs:28-67`、`gui/Headless.cs:160-194` | 靠"能否解析" | 无 | 调用方手工截首个 `{` 到末个 `}` |
| M03 | loopback HTTP REST（24 路由） | 浏览器/本机进程 ↔ 宿主 | `builder/WebUi.cs`（`ApiRoutes` :54-66，分发 :274 起） | HTTP 响应 | 无 | **无认证、无 Origin 校验** |
| M04 | `launch-request.json` dropbox | 游戏 → 宿主 | 写：`api/ntl_ext_launch.gml:77-88`、`api/ntl_modmenu_deploy.gml:5-12`；读：`builder/Program.cs:1531-1545` | **无**（消费即删） | 400 ms 轮询 | 一次性、尽力而为、无请求 id |
| M05 | 标记文件（running/exited） | 宿主 → 游戏 | 写：`builder/Program.cs:1416`、:1430；清理：`api/ntl_ext_launch.gml:58-75` | 无 | 无 | 残留即误判（已实测事故） |
| M06 | `reload.flag` | IDE → 游戏 | 写：`studio/Program.cs:167-176`、`mapedit/.../CodeWorkspace.cs:1575`；读：`api/ntl_hotreload_check.gml:8-12` | 无 | 游戏侧 60 帧 | 写完即认为送出；读后删 |
| M07 | `dr-api.log` 日志 | 游戏 → 外部 | `api/scr_ntl_init.gml:8`、`api/ntl_log.gml:32`；消费 `studio/Program.cs:179-190`、`gui/UiLogic.cs:137-186` | 无 | 增量偏移 | 无轮转；文本无结构 |
| M08 | 构建期 JSON 产物 | 构建 → 运行时/前端 | `builder/ApiRegistry.cs:18-115` 等 | 无 | — | 单向；schemaVersion 只写不读 |
| M09 | agent 文件协议 | 双向（队列式） | 游戏侧 `api/ntl_agent_*.gml`（25 个）；客户端 `tools/agentctl.py`（457 行） | seq 配对（隐式） | 心跳 30 s | 无 ack 帧、无版本、无认证、append 无限增长 |
| M10 | 控制台命令通道（进程内） | 客户端 → 游戏（经 M09） | `api/ntl_console_register.gml:21-30`、`api/ntl_console_exec.gml:50-201` | 命令返回字符串 | 无 | "注册表只做展示、执行靠 if 链"双源 |
| M11 | 存活探测 | 观察方 → 被观察方 | `Process.GetProcessesByName("DELTARUNE")`（`builder/Program.cs:1624`、`builder/DeploySession.cs:89`）；`state.stamp` mtime | — | 2.5 s / 3 s / 6 s 三种口径 | 三处阈值不一致 |
| M12 | 命名互斥体单实例 | 进程间互斥 | `builder/WatchAutostart.cs:20` `Local\NeutraledWatchExternal`；:37-41 | 创建失败即退出 | — | 只做互斥，不传数据 |
| M13 | Windows 计划任务 | 系统 → 宿主 | `builder/WatchAutostart.cs:87-93`、:340-359、:422-440 | schtasks 输出 | 20 s | 任务重复触发靠策略抑制 |
| M14 | Win32 窗口/键盘注入 | 宿主 → 外部窗口 | `builder/WinFocus.cs:247-283`（`WM_CHAR/WM_KEYDOWN`）、:319-340 | 无 | 20 s（等窗口） | 焦点竞态；需前台权限 |
| M15 | `steam://` URI 拉起 | 宿主 → Steam → 游戏 | `builder/Program.cs:1566`、:1612、:4114；`builder/SelfTest.cs:139` | 无 | 无 | 完全异步、无句柄 |
| M16 | 进程内插件 ABI | 宿主 ↔ 插件（同进程） | `sdk/.../Contract.cs:87-140`；`builder/PluginHost.cs:156-218` | 返回值 | 无 | **不是 IPC**；插件拥有宿主全权 |
| M17 | 外部工具产物约定 | 宿主 → 外部工具 | `xdelta3`（`builder/ModdingImport.cs:771-800`）、`curl`（`builder/GameBanana.cs:121-149`）、`powershell`（`builder/Installer.cs:355-370`） | **按产物存在/长度判成败** | 部分有 | 不看退出码，失败信息被吞入变量 |

### 4.2 关键机制详述

#### M01 子进程行流（当前唯一的"调用+结果"通道）

- `gui/Program.cs:274-304` `RunBuilderAsync`：`FileName = SelfExe`（:285）、`Arguments` 为拼接字符串（:286，无转义层）、双路 `RedirectStandardOutput/Error`（:287-288）、UTF-8 双编码（:289-293）、`UseShellExecute=false` + `CreateNoWindow=true` + `WorkingDirectory=NeutraledRoot`（:289-293）、**两个 `DataReceived` 都只调同一个 `onLine`**（:296-297）→ stderr 与 stdout 无法区分；`ct.Register(→Kill(true))`（:301）；`return ExitCode`（:303）。**无内置超时**。
- `studio/Program.cs:129-150` 与 gui 版几乎逐行相同（同缺陷）。
- `gui/MainForm.cs:1818-1836` 同步版：`ReadToEnd(stdout)` + `WaitForExit()`，**只读 stdout、stderr 被重定向但不读**（:1823-1826）→ stderr 管道写满即死锁。
- `mapedit/src/ntl-mapedit/CodeWorkspace.cs:1187-1253`：`ProcessStartInfo`（:1197-1203）、`Environment.ProcessPath`（:1205）、dotnet 宿主特判（:1206-1219）、`Exited` 回调按 `ExitCode==0` 判成败（:1225-1241）、无超时无取消。
- 已知反例：`builder/WatchAutostart.cs:85-86`、:362-369 注释记录"子进程继承 stdout/stderr 句柄导致父进程读不到 EOF、PowerShell 管道冻结"的实测坑。

**对 Bridge 的意义**：这是最容易被误当作"桥"的通道，但它没有请求关联、没有超时、没有事件流、失败与成功共用一条文本流。

#### M02 JSON-over-stdout（当前唯一"机器可读契约"范式）

- 能力白名单：`builder/Program.cs:857-862` `JsonCapable`（约 20 个主命令）；`PureJson` 9 个：`mod-list / search / route-probe / install-id / install-url / fetch / fetch-mod / restore / restore-session`（:865-866）。未列入者传 `--json` 只在 stderr 打一句提示，行为不变（:594-595）。
- 稳定输出先例：`builder/ModScanner.cs:136` `BuildJson` → `{schemaVersion:1, gameRoot, modsRoot, count, enabledCount, warnings[], mods[{name,id,author,chapter,version,enabled,path,dir}]}`；:119 声明"stdout 必须纯 JSON，解析失败进 warnings 而不是混进 stdout"；:125-131 按 `(Chapter,Name,Id)` 排序保证可 diff。
- 消费方：`gui/ModInstallBridge.cs:28-67` 从文本中截取**第一个 `{` 到最后一个 `}`** 再解析；`gui/Headless.cs:160-194` 同样截取后重序列化。**没有任何消息边界/长度前缀/请求 id**。

#### M03 loopback HTTP REST（现有唯一的请求/响应面）

- `System.Net.HttpListener`；`ApiRoutes` 24 条（`builder/WebUi.cs:54-66`）；真正分发是 `HandleAsync` 内 `switch (method + " " + path)` 的 24 个 case。
- 绑定：只绑 loopback，`DefaultPort=7931`（:36），占用则 `port+i` 重试，最多 6 次（:38、:101-123）；全失败 `return 1`。
- 准入：仅 `req.IsLocal && IsLoopback(RemoteEndPoint)`（:253）否则 403。**无 token、无 Origin/Referer、无 CORS、无 CSRF、无 Content-Type 校验**（grep 0 命中）。
- 请求体上限 1 MB（:37 `MaxBody`）；路径/ID 过 `SafeToken`（:884-890：非空、≤96 字符、不含 `..`、不含 `/` ``、不含文件名非法字符）。
- 唯一会写部署状态的端点是 `POST /api/deploy`（:719-738）：依赖注入的 `DeployHook`（:26-28），未注入返回 501；成功返回 `{ok, chapter, code}`，失败返回 500 + 中文错误。**同步阻塞、无进度、无 job id、无取消、无 output**。
- `/api/status` 返回 `{gameRoot, platform, chapterSuffix, mods, leafMods, enabled, partial, profiles[], active_profile, lang, theme, version=Paths.ApiVersion(), port, from:"web"}`（:292-309）。**没有任何端点读取游戏运行期状态**。
- 生命周期：`--auto-stop` 空闲看门狗默认 120 s（:39 `IdleDefaultMs`，`NTL_WEB_IDLE_MS` 可覆盖）；`POST /api/shutdown` 先回 `{ok:true}` 再退出；退出码 0/1/2/3（:70-75）。
- 静态文件：`LocateWebRoot`（:756-768）、`ServeStatic`（:789-813，先拒 `..` 再全路径前缀比对，`Cache-Control: no-store`）。
- `CaptureConsole`（:1089-1103）：`lock(ConsoleGate)` + `Console.SetOut` + try/finally 还原——**进程级全局状态**，只能在串行上下文使用。

#### M04 `launch-request.json`（现有唯一的"游戏→外部"结构化请求）

- 游戏侧写：`api/ntl_ext_launch.gml:77` 起（字段 `exe/args/cwd/name`，纯 ASCII，`:88` 读回确认）、`api/ntl_modmenu_deploy.gml:5-12`（`{"action":"deploy","name":"panel"}`）；写后置 `global.ntl_modmenu_exit` 让游戏自杀式退出（:20）。
- 宿主侧读：`builder/Program.cs:1482` `WatchExternal`；双候选路径（`<game_root>/Neutraled/` 与 `<local-app-data>\DELTARUNE\Neutraled/`，:1500-1505，注释 :1497-1499 解释 GM 写重定向）；400 ms 轮询（:1528）；读到后 `Sleep(300)` 等落盘、`ReadAllText`、**`File.Delete` 消费即删**（:1531-1537）；`action=="deploy"` 时等游戏退出（最多 80×250 ms）再启动自身 `--deploy-all`（:1547-1561）；总期限 12 h（:1522）。
- **无请求 id、无回执文件、无超时反馈**。写入方永远不知道对方是否收到。

#### M06 `reload.flag`（一次性信号）

- 写：`studio/Program.cs:167-176`（内容 `DateTime.ToString("O")`）、`mapedit/.../CodeWorkspace.cs:1575`。
- 读：`api/ntl_hotreload_check.gml:8-17`，游戏侧每 60 帧检查一次，`file_delete` 后重载 live 脚本。
- 语义：**文件存在即请求**；读后删；无确认、无结果回传（重载成功与否只能从 `dr-api.log` 推断）。

#### M07 `dr-api.log`（游戏→外部的"伪实时"通道）

- 写：`api/scr_ntl_init.gml:8` `global.ntl_log_path = "Neutraled/dr-api.log"`（相对路径 → 落 GM 沙箱 `game_save_id`）；`api/ntl_log.gml:32` `file_text_open_append`；写失败回退 `show_debug_message`（:55），每 60 次调用重试一次（:18）。
- 读：`studio/Program.cs:179-190`（尾部 N 行）、`gui/UiLogic.cs:137-186`（按文件长度偏移增量，游标存 `gui-alerts.json`）、`builder/SelfTest.cs:129-164`（启动后 grep 关键字）。

#### M09 agent 文件协议（当前最完整的"双向"通道）

- 目录：`api/ntl_agent_dir.gml:4` `program_directory + "Neutraled/agent/"`（**无回退分支**；与 `ntl_rt_*` 的三层回退不同）。
- 文件与语义（`docs/AGENT_PROTOCOL.md` §2 与源码逐条对齐后）：`mode.flag`（客户端写、游戏只 `file_exists`，`ntl_agent_tick.gml:42`）、`heartbeat.txt`（游戏读，30 s 不变即释放独占，`ntl_agent_tick.gml:82,99`）、`inbox.txt`（`#<seq>` 头 + 每行一命令）、`outbox.ndjson`（`{"seq","i","cmd","out"}`，`ntl_agent_consume.gml:26-27`）、`state.json`（每 60 帧 1 Hz 覆盖写，`ntl_agent_tick.gml:161`）、`state.stamp`（仅在写成功后更新，`ntl_agent_write_state.gml:5`）、`event.log`（append：on/off/f12/heartbeat-timeout/consume）、`instances.json`、`rooms.json`、`battle.json`、`snap/ch<N>/room_*.json`。
- 解析：`ntl_agent_consume.gml:10-15`——首行必须 `#`；`seq` 必须 `is_real`；**`seq <= 已处理值整批丢弃`**（相等也丢，:14）；按内容去重（`ntl_agent_tick.gml:114`，注释 :109-110 记录 `file_size` 曾对绝对路径恒 `-1` 导致通道静默失效）。
- 客户端：`tools/agentctl.py`——毫秒时间戳保证 seq 跨进程单调（:79）；outbox 按文件大小游标、文件变短则重置（:195-225）；`send()` 每 0.12 s 轮询、超时返回空列表（:176-193）；`is_frozen(2.5)` 用 mtime（:234-242、:292-295）；`ensure()` 先清 inbox 再写 mode.flag（:131-135）；`relaunch()` 用 taskkill + `steam://` 再自动导航（:356-414）。
- 写入可靠性：`ntl_agent_write.gml:8-24` 重试 2 次并**回读校验**，但**只校验长度 > 0**，同长度截断/半截内容发现不了；append 通道（outbox/event.log/outbox.txt）**完全无回读**（`ntl_agent_append.gml:6-11`）。
- 未覆盖旁路：`ntl_agent_walk_tick.gml:33` 写 `outbox.txt`（纯文本、无 seq），`agentctl.py` 不读、文档不写 → **walk 结果实际无人消费**。
- 无版本字段：`ntl_agent_state.gml` 全文无 `schema/version/proto`；唯一"进程标识"是 `ntl_agent_tick.gml:12` 的随机 `boot`。

#### M10 控制台命令通道（进程内，非跨进程）

- 注册表：`api/ntl_console_register.gml:21-30`（`ds_map`：desc/fn/usage/cat/scope/mod/handler；同名 `ds_map_replace`，无冲突保护）。
- 执行：`api/ntl_console_exec.gml` 先别名展开（:34-45），再**硬编码 if 链**（:50-186），再 `ntl_console_power`（:186），最后注册表分派（:189-201）；小写重试（:206-216）；未识别 + did-you-mean（:219-240）。
- 双源问题：内置命令注册时 `fn = -1`（`ntl_console_cmds_builtin.gml:11`），`exec.gml:200` 的 `script_execute` 分支对其**永不命中**——"注册表只做展示、执行靠 if 链"。
- 命令总数：内置 66 条 `_R(...)`、7 个分类（含 mod）。
- 落盘分支仅 3 处：`save` → `Neutraled/logs/<name>.txt`（`ntl_console_save.gml:5`）、`hist save` → `Neutraled/console-history.txt`（`ntl_console_history_save.gml:5`）、`dump` → `Neutraled/logs/dump-`（`ntl_console_power.gml:235`）。

### 4.3 其余机制简述

- **M08 构建期 JSON**：`api-registry.json`（`builder/ApiRegistry.cs:22`，:90-91 注释：全量版必须单行不缩进，因游戏侧逐行拼接是 O(n²)，实测 19.6 s 卡顿）、`ns-registry.json`（:105，只有 mods 段，开机读取）、`hook-registry.json`、`chapters-external.json`、`deploy-state.json`、`baseline.json` 等。**单向、无回执**。
- **M11 存活探测**：三种口径并存——`Process.GetProcessesByName`（`builder/Program.cs:1624`）、`state.stamp` mtime（`agentmode/traverse/ntl.py:67-74`，`alive(max_age=6.0)`）、`state.json` mtime（`agentctl.py:234-242`，2.5 s）。同一语义三套阈值，是明确的现状混乱点。
- **M12/M13 单实例与计划任务**：互斥体 `Local\NeutraledWatchExternal`（`builder/WatchAutostart.cs:20`，每登录会话一个）；计划任务 `NeutraledWatcher`（:22）：`LogonType=InteractiveToken`、`RunLevel=LeastPrivilege`、`ExecutionTimeLimit=PT0S`、`Repetition Interval=PT1M`、`MultipleInstancesPolicy=IgnoreNew`（:340-359），通过 `wscript.exe //B //Nologo <vbs>` 拉起（`scripts/watch-external.vbs:13`）。
- **M14 窗口/键盘**：`SetForegroundWindow`/`AttachThreadInput`/`PostMessageW(WM_CHAR/WM_KEYDOWN)`（`builder/WinFocus.cs:247-283`）；`--send-keys` 与 `--focus-test` 使用。**不是数据通道**。
- **M15 `steam://`**：唯一"启动游戏"路径（`builder/Program.cs:4114-4121`），无句柄/无退出码。
- **M16 插件 ABI**：`Contract.cs` 由两侧源码链接共享（`builder/Neutraled.Builder.csproj:55`），每插件一个 collectible `AssemblyLoadContext`（`builder/PluginHost.cs:156`），`Resolving` 短路回宿主类型（:163-168），`LoadFromAssemblyPath`（:179）。7 项"权限"仅是**合作式声明**（`Contract.cs:16-20` 明确"插件是进程内 C#，无法沙箱"）。
- **M17 外部工具**：`xdelta3`（`ModdingImport.cs:771-800`，看退出码 + 产物存在）、`DeltaImport.cs:133-144`、`curl`（`GameBanana.cs:121-149`，**不看退出码**，按文件长度判成功，4 次重试 1.5 s 退避）、`powershell` 建快捷方式（`Installer.cs:355-370`，只看 `.lnk` 是否生成）。

---

## 5. 文件、状态与协议文件清单

### 5.1 两个根（必须双查）

| 根 | 谁写 | 谁读 | 说明 |
|---|---|---|---|
| `<game_root>/Neutraled/` | builder/宿主、部分游戏写入（绝对路径） | 双方 | 构建产物、状态、插件、主题、语言包、`launch-request.json`（install 区回退路径） |
| `<local-app-data>\DELTARUNE\Neutraled` | 游戏（GM 沙箱重定向的相对路径写入）、builder 镜像 | 双方 | `config.json` 镜像、`external-running.txt`、`external-exited.txt`、`launch-request.json`（主路径）、`dr-api.log` |
| `<game_root>/Neutraled/agent/` | 客户端（inbox/mode/heartbeat）+ 游戏（outbox/state/event/snap） | 双方 | **只有 `program_directory` 一条构造式**，无回退 |
| `Neutraled/.tmp/` | builder | builder | 同卷临时区（`KristalMerge.cs:18` 注释：`%TEMP%` 可能对子进程被拒） |

### 5.2 关键状态/协议文件

| 路径 | 写者 | 读者 | 语义 | 原子性 | 版本字段 |
|---|---|---|---|---|---|
| `Neutraled/launch-request.json` | 游戏 | 守候进程 | 一次性启动/部署请求 | 无（覆盖写；消费即删） | 无（`action/name/exe/args/cwd`） |
| `Neutraled/external-running.txt`、`external-exited.txt` | 宿主 | 游戏 | 外部引擎存活/退出的标记 | 无 | 无 |
| `Neutraled/reload.flag` | IDE/Studio | 游戏 | 热重载请求 | 无 | 无 |
| `Neutraled/agent/inbox.txt` | 客户端 | 游戏 | 命令批（`#seq` + 行） | 无 | 无（seq 在内容里） |
| `Neutraled/agent/outbox.ndjson` | 游戏 | 客户端 | 命令结果（append） | append | 无 |
| `Neutraled/agent/state.json` | 游戏 | 客户端 | 运行期快照（1 Hz） | **非原子覆盖** | **无** |
| `Neutraled/agent/state.stamp` | 游戏 | 客户端 | 写成功的证据（mtime） | 覆盖 | 无 |
| `Neutraled/agent/event.log` | 游戏 | 客户端/人 | 生命周期事件（append） | append | 无 |
| `Neutraled/deploy-session.json` | builder | builder | 部署会话（可续跑/回滚凭据） | `SafeWrite` | `Version=1` |
| `Neutraled/deploy-state.json` | builder | builder/GUI | 每章部署状态与 apiVersion | `SafeWrite` | `schemaVersion:1` |
| `Neutraled/baseline.json` | builder | builder | 基线账本（唯一真相，永不隐式重写） | `SafeWrite` | `LedgerVersion=1` |
| `Neutraled/api-registry.json`、`ns-registry.json` | builder | 游戏 | API/命名空间注册表 | `SafeWrite` | `version:1` |
| `Neutraled/config.json`（+存档区镜像） | builder / 用户 | 双方 | 配置 | `SafeWrite` | `schema_version:2` |
| `Neutraled/gui_deploy.txt`、`gui-alerts.json` | GUI | GUI | GUI 本地偏好/日志游标 | 普通写 | 无 |
| `Neutraled/logs/watch-external.log` | 守候进程 | 人 | 守候进程日志 | append | 无 |
| `Neutraled/logs/<name>.txt`、`console-history.txt` | 游戏（`save`/`hist save`） | 人 | 控制台输出落盘 | 无回读 | 无 |

### 5.3 文件层已知坑（都已在源码注释或实测记录中出现）

1. **GM 写路径重定向**：相对路径写入落 `game_save_id` 沙箱（`api/ntl_rt_probe.gml:4-6` 记录实测规则），故消费方必须双路径查找；`launch-request.json` 的读写两端各自做了这件事（`builder/Program.cs:1500-1505`、`api/ntl_ext_launch.gml:44-47`）。
2. **junction 断裂**：`Neutraled/` 若是指向存档区的目录 junction，断裂后所有文件写入静默失败（连日志都写不出）；`api/ntl_rt_repair.gml:14-49` 有三层回退，`api/ntl_rt_retry.gml:10` 900 帧（≈15 s）后放弃。
3. **编码**：GML `file_text_write_string` 写 GBK；`state.json` 非 ASCII 一律 `\uXXXX`（`ntl_agent_esc.gml:22-32`）；`inbox` 只用 ASCII。
4. **BOM**：读取统一走 `ntl_live_file_read` 剥 BOM（`api/ntl_live_file_read.gml:16`，注释：74 个 mod 里 23 个 `mod.json` 带 BOM）。
5. **`file_size()` 被同名脚本资源遮蔽**：`ntl_agent_write.gml:18-20` 实测抛 `Variable <unknown_object>.file_size(...) not set`，改用回读长度。
6. **无文件锁**：全仓 `LockFileEx`/`.lock`/`flock` 0 命中；并发保护只有命名互斥体（单实例）与写入重试。`Paths.SafeWrite` 刻意不用 temp+rename（`builder/Paths.cs:172-179` 实测：6 进程并发裸写失败 1403/2400，temp+Replace 更差 2399/2400，WriteAllText+退避重试 0/2400）；`Injector.WriteTmpAndMove` 恰好相反（15 MB 大文件需要原子性，8 次重试）。
7. **append 无界**：`outbox.ndjson`/`event.log`/`outbox.txt` 只增不减，游戏侧 `ntl_agent_*.gml` 内 `file_delete` **0 命中**。
8. **`state.json` 非原子**：直接截断重写，客户端读侧无解析失败重试 → 可能读到半截 JSON `[推断]`。

---

## 6. stdout/stderr 与退出码约定

### 6.1 流约定

| 项 | 现状 |
|---|---|
| stdout | 人类可读输出**与**错误信息（`Console.WriteLine(L("[错误] …"))` 遍布）；`Paths.Log` 也是 stdout（`builder/Paths.cs:170`） |
| stderr | 全仓仅 16 处 `Console.Error`（builder 15 处：`CliFeatures.cs:104,312,342,516,517`、`CliHelp.cs:95`、`GbSearch.cs:149,171`、`InstallFlow.cs:152,274`、`PackageRouter.cs:197,203,211`、`Program.cs:191,595`） |
| `--json` 分流 | 三种手写模式：白名单提前 return（`Program.cs:594-598`）、整体重定向 `Console.SetOut(Console.Error)`（`InstallFlow.cs:152`）、逐条选流（`GbSearch.cs:149`、`PackageRouter.cs:197`） |
| 日志框架 | **无**（`LogLevel/--verbose/--quiet` 全局开关 0 命中）；`quiet` 只是内部 bool 参数 |
| 着色/进度 | **无**（ANSI/Console.ForegroundColor 0 命中） |

### 6.2 退出码

| 码 | 语义 | 依据 |
|---|---|---|
| 0 | 成功；**裸跑无参也是 0**（打印帮助） | `builder/Program.cs:876-884` |
| 1 | 未捕获异常 / 依赖失败 / 自检失败 / 聚合门禁有问题 | `Program.cs:191,785-790`；`SelfTest.cs:207-208`；`Program.cs:57,63` |
| 2 | 用法错误（多主命令、缺值、未知开关、非法章节、`--game` 不存在、headless 无子命令） | `Program.cs:163-175,562-592`；`CliFeatures.cs:102-106`；`gui/Headless.cs:56` |
| 3 | "被拒绝/需用户先处理"（各模块自定） | 还原校验失败 `Program.cs:2304,2350,2453`；基线失败 :2861,2872；`GameUpdate.cs:675-677`；`Baseline.cs:754-756`；`Installer.cs:424-429`；Web 已在运行 `WebUi.cs:86-89` |
| 4 | 仅 `DeploySession.cs:115,123,127`：无会话/会话解析失败 | `builder/DeploySession.cs` |
| 0/2/3 | `--update-check` 专用 | `builder/GameUpdate.cs:838-839` 成文注释 |
| 0/1/2/3 | Web UI 启动：正常/端口失败/游戏根非法/重复启动 | `builder/WebUi.cs:70-75` |
| 0/1/2 | `--headless`：通过/失败/参数错 | `gui/Headless.cs:9` |

**没有全局码表**；同一码在不同命令下含义不同（3 至少有 8 种含义）。消费方（`gui/UiLogic.cs:80-92`）只能按命令逐个映射。

### 6.3 下游消费方式

- 截取 JSON：`gui/ModInstallBridge.cs:28-67`、`gui/Headless.cs:160-194`。
- 透传退出码：`scripts/launch.ps1:31-32`、`test.ps1:21-39`（取某 block 输出的**最后一行**当退出码）。
- 不信退出码、改断结论行：`tools/verify-fast.ps1:96-152`（`2>&1 | Tee-Object` 后正则断言，且"child script exit=0 也算失败"）、`tools/selftest-gate.ps1:150-249`（必须恰 1 条 `MAPEDIT-TEST PASS` 且为最后一条，缺行即失败）。

---

## 7. 会话与生命周期现状

| 概念 | 现有实现 | 生命周期 | 超时/期限 | 崩溃恢复 |
|---|---|---|---|---|
| 部署会话 | `Neutraled/deploy-session.json`（`DeploySession.cs:26-86`） | 由 `--launch` 写入，逐章恢复全部成功才删 | 游戏运行中拒绝非 dry-run（:89） | **有**：文件存在 + 游戏未运行 → 可续跑；失败保留文件 |
| 守候进程会话 | `--watch-external`（`Program.cs:1482-1632`） | 常驻；互斥体单实例；计划任务每分钟兜底 | 总期限 12 h；轮询 400 ms | 有：启动时清残留标记、修复 junction、`RecoverHiddenGame` |
| agent 独占 | `mode.flag` + `heartbeat.txt` | 15 帧内生效；`agent off` 是**软关闭**（mode.flag 仍在会自动重开） | 心跳 30 s 不变→释放；F12 人工归还 | 有：进入瞬间快照 inbox 防重放；客户端 `ensure()` 先清 inbox |
| Web UI 会话 | 无会话对象；只有"服务是否在跑" | 进程生命周期 | `--auto-stop` 默认 120 s 空闲 | 无 |
| 热重载 | `reload.flag` 一次性文件 | 单次 | 游戏侧 60 帧轮询 | 无（无结果回传） |
| 游戏存活 | 进程名 / `state.stamp` mtime / `state.json` mtime | — | 2.5 s / 3 s / 6 s 三套 | 无统一判定 |
| 连接/会话对象 | **未发现** | — | — | — |

**关键结论**：仓库里存在多个"会话"概念（部署会话、守候会话、agent 独占、Web 服务），但**没有一个是"连接会话"**——没有 connection id、没有 per-client 状态、没有连接级超时与重放窗口。

---

## 8. 安全与权限现状

### 8.1 信任模型（现状事实）

- 本机进程**默认可信**：Web UI 只校验来源是 loopback（`WebUi.cs:253`），本机任意程序/任意网页脚本都能调用全部 24 个端点（含 `/api/deploy`、`/api/shutdown`）。`docs/WEBUI.md` 自己写明"无认证/无登录/cookie/token——本机任何能发 HTTP 的程序都能调所有端点"。
- 游戏侧 agent 目录**无认证**：`api/ntl_agent_*.gml` 与 `tools/agentctl.py` 对 `token|auth|secret|signature|nonce|password` **0 命中**。任何能写该目录的本机进程可完整驱动游戏，包括 `eval`（任意 Lua）、`exec`、`crash`。
- 插件**无沙箱**：进程内 ALC 直调宿主，7 项 permission 只是声明（`Contract.cs:16-20`、`sdk/README.md` §4："a plugin is not a security sandbox"）。
- 键盘守卫**不是安全边界**：它是构建期文本替换（`builder/Injector.cs:1359-1362` 把 `keyboard_check(` → `ntl_kb_guard_check(`），原版 `data.win` 上不存在。

### 8.2 面与缺口

| 面 | 现有控制 | 缺口 |
|---|---|---|
| HTTP loopback | `IsLocal` + loopback 判定、1 MB 上限、`SafeToken`、静态文件前缀校验、默认不开外网 | 无认证、无 Origin/Host 校验、无 CSRF token、无 Content-Type 校验、写端点无审计 |
| 文件协议 | 路径常量集中（`Paths.cs`）、`SafeToken`（仅 HTTP 侧） | 任意本机进程可写 `launch-request.json`/`reload.flag`/agent 目录；无签名、无 ACL 说明 |
| agent 通道 | 独占语义（吞真实键盘）、HUD 提示 | 无认证、无来源校验、`eval` 全权 |
| 插件 | 合作式 permission + `min_builder` 检查 | 无强制隔离 |
| 更新/下载 | `curl` + 长度校验 | 无签名校验（未见哈希/签名步骤） |
| 凭据 | 仓库内未见 token/密钥 | 若 Bridge 引入 token，需定义存放与轮换 |

---

## 9. 版本与兼容现状

| 版本概念 | 值 | 位置 | 谁读 |
|---|---|---|---|
| Neutraled API 兼容层版本 | `1.1.1` | `builder/Paths.cs:114` | 缓存签名（`Cache.cs:236,513`）、`installed.json`、`/api/status.version`、插件 `min_builder` 检查（`Plugins.cs:192-209`） |
| 产品版本 | `1.2.1` | `builder/Neutraled.Builder.csproj:13`；`Paths.ProductVersion()`（`Paths.cs:118-132`） | `--version`、UI 展示 |
| 游戏侧运行时版本 | `global.ntl_version = "1.1.0"`、`global.ntl_live_api = "1.2.0"` | `api/scr_ntl_init.gml:13-14` | 游戏内、mod 声明检查 |
| mod 声明 api_version | 任意 | `api/ntl_api_version_check.gml:4-14` | **只比主版本号，不匹配仅 `ntl_log` 警告，不阻断加载** |
| 配置 schema | `2` | `builder/ConfigSchema.cs:27`、:254-275、:440-487 | builder（唯一有真迁移的字段） |
| JSON `schemaVersion` | 全部硬编码 `1` | `BackupStatus.cs:113`、`Baseline.cs:787`、`CliHelp.cs:193`、`DeployState.cs:140`、`ModScanner.cs:156`、`GbSearch.cs:55,109`、`FrontendMatrix.cs:112`、`InstallFlow.cs:101,256`、`PackageRouter.cs:220`、`Profiles.cs:740`、`ConfigSchema.cs:254,446` | **无任何读侧分支**——版本字段只写不读 |
| 插件契约版本 | `min_builder` vs `Paths.ApiVersion()` | `Plugins.cs:192-209` | builder；`CompareVersion` 宽松（`TryParse` 失败退回字典序，`1.2.10` vs `1.2.9` 会判错） |
| agent 协议版本 | **无** | `api/ntl_agent_state.gml` 全文无版本字段 | — |

**结论**：现存"版本兼容"是**单向、离线、事后**的（写版本号 → 读方比对/忽略），不存在**运行期双向版本协商**，也没有任何"客户端-服务端"握手。若 Bridge 需要协议版本，必须新建机制，不能复用现有字段作为协商手段。

---

## 10. 明确「未发现」的机制

以下在本基线**未发现**，附检索范围与模式（均返回 0 命中，除非注明）：

| 机制 | 检索范围 | 模式 |
|---|---|---|
| 命名管道 | `*.cs` 全树 + `api/*.gml` | `NamedPipe`、`\\.\pipe`、`PipeStream`、`\bpipe\b` |
| 共享内存 | 同上 | `MemoryMappedFile`、`CreateFileMapping`、`shared_memory` |
| 原始 socket | 同上 | `TcpListener`、`TcpClient`、`UdpClient`、`new Socket(`、`Dns.`、`tcp`、`udp` |
| HTTP 客户端（本地服务） | `gui/`、`studio/`、`mapedit/` | 无任何 `localhost:7931` 调用点；`gui/MainForm.cs:1497` 的 `HttpClient` 访问的是 GameBanana 外网 |
| WebSocket / SSE | `*.cs`、`web/` | `WebSocket`、`text/event-stream`、`EventSource` |
| JSON-RPC / gRPC | `*.cs` | `JsonRpc`、`JSON-RPC`、`gRPC`、`MarshalByRefObject` |
| 文件系统监视 | `*.cs`、`*.gml` | `FileSystemWatcher`（全部轮询：400 ms / 3 帧 / 15 帧 / 30 帧 / 60 帧） |
| stdin 协议 | `*.cs` | `Console.ReadLine`、`StandardInput`（builder 从不读 stdin） |
| 文件锁 | `*.cs`、`*.gml` | `LockFileEx`、`.lock`、`flock`、`FileMode.CreateNew` 用于互斥 |
| 认证 / 授权 | `builder/WebUi.cs`、`api/ntl_agent_*.gml`、`tools/agentctl.py` | `token`、`auth`、`Authorization`、`Origin`、`Referer`、`CORS`、`csrf`、`secret`、`signature`、`nonce` |
| 协议版本协商 | 全树 | `schemaVersion` 仅写侧常量；无读侧分支；无 `Accept`/`Upgrade`/`protocol` 协商 |
| 请求 id / 关联 | 全树 | `requestId`、`correlation`、`traceId`、`span` 0 命中 |
| 重试 / 去重 / 幂等键 | 全树 | 仅 `SafeWrite` 与 `WriteTmpAndMove` 的 IO 重试；无业务级幂等键 |
| 网络监听（除 HttpListener） | `*.cs` | `HttpListener` 17 处全在 `builder/WebUi.cs` |
| 游戏进程内存读取 / 注入读值 | 全树 | 无（唯一"注入"是构建期写 `data.win`） |

---

## 11. 对 Bridge 的结构性约束（由现状推导）

| 编号 | 约束 | 依据 |
|---|---|---|
| C-1 | 游戏侧**永远不能**作为连接发起方；Bridge 若需游戏状态，只能由宿主读文件 | `api/ntl_ext_launch.gml:2-7` 等 5 处注释 |
| C-2 | 任何依赖"游戏进程内 socket/HTTP 服务"的方案不可行（无相应内置函数） | 同上 + `api/` grep `network_/http_/socket` = 0 |
| C-3 | 消费方必须双路径查找（install 区 + 存档区） | `builder/Program.cs:1500-1505` |
| C-4 | 现有行流通道无消息边界、无超时、stderr 混流，不能直接承载协议帧 | `gui/Program.cs:296-303` |
| C-5 | 现有 HTTP 面**无认证**，不可作为 Bridge 的现成传输层直接复用 | `builder/WebUi.cs:253` |
| C-6 | 事件必须自带 staleness 语义（游戏可能崩溃、文件可能过期） | 心跳/mtime 现状（§7） |
| C-7 | "已发送"≠"已生效"：文件协议全靠消费方删除/轮询，需显式 ack 或可观测确认 | `reload.flag`、`launch-request.json` |
| C-8 | 部署路径存在 15 MB 级整体替换与缓存签名，Bridge 只能是**观察者**，不能成为第二个事实源 | `Injector.cs:129-160`、`Cache.cs:480-500` |
| C-9 | 既有输出契约是"稳定文本行 + 事后正则"，新增 JSONL 事件流需与既有 `--json` 白名单共存 | `builder/Program.cs:857-866`、`tools/verify-fast.ps1:96-152` |
| C-10 | 单 exe 多形态：Bridge 端点不能假设独立 `ntl-builder.exe` 存在 | `builder/Neutraled.Builder.csproj:4-6` |

---

## 12. 可复用资产与反例

### 12.1 可复用（协议纪律层面）

1. **`--json` 白名单 + 纯 JSON 承诺**（`Program.cs:857-866`、`ModScanner.cs:119`）：新增事件流可沿用"只列白名单命令"的思路。
2. **稳定排序 + `warnings[]` 旁路**（`ModScanner.cs:125-131`）：可 diff、可断言，错误不污染主通道。
3. **结论行 + fail-closed 正则**（`tools/selftest-gate.ps1:150-249`、`tools/verify-fast.ps1:96-152`）：缺行即失败，适合 Bridge 契约测试。
4. **`SafeToken`**（`WebUi.cs:884-890`）：路径/ID 校验范式。
5. **构建身份探针**（`gui/SelfTestGuard.cs:26-100`：`GUARD assembly=… sha256=`）：可用于"客户端/宿主版本一致性"校验。
6. **双路径查找**（`Program.cs:1497-1505`）与 **`SafeWrite` 退避重试**（`Paths.cs:172-196`）：文件层可靠性范式。
7. **`CaptureConsole`**（`WebUi.cs:1089-1103`）：不改子模块签名取回人类输出；但为进程级全局状态，需串行化，**不建议**用于并发事件流。

### 12.2 反例（不要复制）

1. `ReadToEnd(stdout)` + `WaitForExit()` 且不读 stderr（`gui/MainForm.cs:1818-1836`）→ 死锁面。
2. 调用方手工截取 `{`…`}`（`gui/ModInstallBridge.cs:28-67`、`gui/Headless.cs:176`）→ 无边界，遇到嵌套/前后垃圾即误判。
3. 无超时的子进程等待（`gui/Program.cs:274-304`）→ 卡死无解。
4. "写完即认为送出"的文件信号（`reload.flag`、`launch-request.json`）→ 无 ack。
5. 版本字段只写不读（全部 `schemaVersion:1`）→ 假兼容。

---

## 13. 文档声明 vs 源码偏差（Bridge 不能直接采信文档）

| 文档 | 声明 | 源码事实 | 判定 |
|---|---|---|---|
| `docs/AGENT_PROTOCOL.md:36` | "前 5 条之外一律转发控制台命令" | 实有 13+ 个 agent 专有前缀（state/snapshot/agent off/input/btn/probe/shot/skip/fastfwd/walk/instances/battleinfo/rooms/tp） | **文档低估** |
| `docs/AGENT_PROTOCOL.md:61` | 内置命令含 `give` | `api/*.gml` grep `"give"` **0 命中** | **文档虚构** |
| `docs/AGENT_PROTOCOL.md:98` | 输出 `[agent] state written` | `ntl_agent_cmd.gml:14` 为 `[agent] Status written to state.json` | 不一致 |
| `docs/AGENT_PROTOCOL.md:25` | outbox 只有 `outbox.ndjson` | 另有 `outbox.txt`（`ntl_agent_walk_tick.gml:33`，客户端不读） | **漏记一条通道** |
| `docs/AGENT_PROTOCOL.md:227` | snap 路径 `snap/room_<n>.json` | 已改为 `snap/ch<N>/room_*.json`（`ntl_snap.gml:23-25`） | 过时 |
| `docs/AGENT_PROTOCOL.md:159` | root 阶段写入落存档区 | `ntl_agent_dir.gml:4` 只有一条 `program_directory` 路径 | 文档内部矛盾 |
| `docs/CONSOLE.md:62` | 64 条命令 / 6 分类 | 66 条 / 7 分类（`ntl_console_cmds_builtin.gml`） | 过时 |
| `docs/WEBUI.md` | 22 个端点 | 代码 24 条（`builder/WebUi.cs:54-66`） | 数量不一致 |
| `docs/API_REFERENCE.md` | 无 `ntl_agent_*` 条目 | 25 个文件 | 覆盖缺失 |
| `docs/CLI_REFERENCE.md` 等 7 份文档 | agent 0 处提及 | 存在完整 agent 通道 | 覆盖缺失 |

---

## 14. 证据索引（结论 → 位置）

| 结论 | 位置 |
|---|---|
| 单 exe、builder 为库 | `builder/Neutraled.Builder.csproj:4-6,10`；`gui/Program.cs:133` |
| 参数分派 | `gui/Program.cs:49-133` |
| 子进程调用与缺陷 | `gui/Program.cs:274-304`；`studio/Program.cs:129-150`；`gui/MainForm.cs:1818-1836` |
| JSON-over-stdout 白名单 | `builder/Program.cs:857-866`；`builder/ModScanner.cs:119-136` |
| HTTP 面与无认证 | `builder/WebUi.cs:54-66,101-123,253,719-738,884-890` |
| 部署 hook 注入 | `builder/CliFeatures.cs:504`；`builder/Program.cs:81` |
| 守候进程与 dropbox | `builder/Program.cs:1482-1632` |
| 标记文件 | `builder/Program.cs:1410-1434` |
| 游戏写请求 | `api/ntl_ext_launch.gml:44-104`；`api/ntl_modmenu_deploy.gml:5-20` |
| 热重载 | `studio/Program.cs:167-176`；`api/ntl_hotreload_check.gml:8-17` |
| agent 协议 | `api/ntl_agent_tick.gml:40-161`；`api/ntl_agent_consume.gml:10-30`；`api/ntl_agent_write.gml:8-24`；`tools/agentctl.py:79,131-135,176-242` |
| 控制台双源 | `api/ntl_console_register.gml:21-30`；`api/ntl_console_exec.gml:50-201` |
| 插件 ABI | `sdk/Neutraled.PluginSdk/Contract.cs:16-140`；`builder/PluginHost.cs:156-218`；`builder/Neutraled.Builder.csproj:55` |
| 版本 | `builder/Paths.cs:110-132`；`api/scr_ntl_init.gml:13-14`；`builder/ConfigSchema.cs:27` |
| 单实例/计划任务 | `builder/WatchAutostart.cs:20-41,87-93,340-359,422-440` |
| 退出码 | `builder/Program.cs:163-192,562-592,785-790,876-884`；`builder/WebUi.cs:70-75`；`builder/GameUpdate.cs:838-839` |
| 测试门禁范式 | `tools/verify-fast.ps1:96-152`；`tools/selftest-gate.ps1:150-249` |

---

## 15. 本文件的未决问题（留给 BOUNDARIES/DEPENDENCIES）

1. Bridge 是否应复用 `builder/WebUi.cs` 的 loopback listener（现有唯一请求/响应面），还是新建独立监听/命名管道？（见 `BOUNDARIES.md` §6）
2. 游戏侧状态只能靠文件轮询，Bridge 的"游戏事件"是否需要引入新的游戏侧写点？（涉及 Phase 4 Runtime 边界）
3. 现有 24 个 HTTP 端点中，哪些可以作为 Bridge 的"既有路由"保留，哪些需要认证加固？
4. 观察者语义（不成为第二事实源）如何在契约上强制？
5. 与 `--watch-external` 守候进程的关系：合并、并列、还是让 Bridge 成为守候进程的一部分？