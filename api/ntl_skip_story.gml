/// ntl_skip_story(op, [maxFrames]) —— 「跳过剧情」引擎（玩家与 agent 共用）
/// op = "start" | "stop" | "status" | "tick"
///
/// ★ 与原版「按住 C / Ctrl 快进」的分工（用户已确认那是原版就有的功能，我们不去重复造）：
///   原版快进 = 把打字机动画加速 + 自动连发 Z/X，**每句仍要等玩家推进**（automash_timer 循环），
///   见 dump/ch1/objects/obj_writer.gml:194-212 —— 条件 global.flag[10] == 1 || scr_debug()，
///   键位 button3_h() 读 global.input_held[6]/[9]，即 C 或 Ctrl（scr_controls_default.gml:54-57）。
///   本引擎 = **整段跳过**：自动替玩家连按 Z，直到「剧情不再有变化」才停，一段过场一键走完。
///
/// ★ 注入点为什么是 global.input_pressed[4] / held[4]：
///   obj_time 的 Step_1（depth -9999）每帧先用 keyboard_check 重建 input_pressed/held 三张表；
///   obj_ntl_core 的 Step_1（depth 0，本函数的调用点）比它晚，写进去的值在同一帧里
///   对所有后执行的对象都可见 —— 包括在 Draw_* 里读 button1_p() 的 obj_writer。
///   （这也是 ntl_agent_btn_tick 已经在用、并已被实测证明有效的路径。）
///
/// ★ 停止条件（四重）：
///   1) 连续 300 帧（5 秒）内「房间 / plot / 对话对象数 / 当前对白文本长度 / 全局实例总数」全都没变化，
///      且**当前没有任何 obj_writer 处于「可推进」状态** ⇒ 剧情确实停住了
///      （2026-11-17 真机教训：只看指纹会在「对白等玩家按 Z」时误判为无变化而提前停；
///        现在 writer 处于打字中 halt==0 或等推进 halt==1/2 时一律算「仍在剧情中」）
///   2) 碰到内嵌选项（obj_writer.halt == 5，\\C1/\\C2 触发的 4/5 号 choicer）立刻停
///      —— 选项会改变剧情分支，不能替玩家盲选
///   3) 达到最大帧数（默认 1800 帧 = 30 秒，可用参数覆盖，上限 36000）
///   4) 手动 skipstory off
var _op = string_lower(string_trim(string(argument[0])));
if (!variable_global_exists("ntl_skip_on"))
{
    global.ntl_skip_on = 0;
    global.ntl_skip_next = 0;
    global.ntl_skip_until = 0;
    global.ntl_skip_still = 0;
    global.ntl_skip_sig = "";
    global.ntl_skip_presses = 0;
    global.ntl_skip_reason = "";
    global.ntl_skip_release = 0;
}

if (_op == "start")
{
    var _maxf = 1800;
    if (argument_count > 1)
    {
        var _mv = real(argument[1]);
        if (is_real(_mv) && _mv > 0) _maxf = min(36000, floor(_mv));
    }
    var _fr = 0;
    if (variable_global_exists("ntl_frames")) _fr = global.ntl_frames;
    else if (variable_global_exists("ntl_agent_frame")) _fr = global.ntl_agent_frame;
    global.ntl_skip_on = 1;
    global.ntl_skip_next = _fr + 2;
    global.ntl_skip_until = _fr + _maxf;
    global.ntl_skip_still = 0;
    global.ntl_skip_sig = "";
    global.ntl_skip_presses = 0;
    global.ntl_skip_reason = "";
    return 1;
}
if (_op == "stop")
{
    global.ntl_skip_on = 0;
    // 停手时一定要把虚拟键放掉：否则这个「按住 Z」的假状态会一直留在 guard 里
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_release = 0;
    if (global.ntl_skip_reason == "") global.ntl_skip_reason = "用户停止";
    return 0;
}
if (_op == "status") return global.ntl_skip_on;

// ---------- tick：每帧驱动（由 ntl_console_power_tick 在 obj_ntl_core 的 Step 里调用）----------
if (!variable_global_exists("ntl_skip_tick_calls")) global.ntl_skip_tick_calls = 0;
global.ntl_skip_tick_calls += 1;
if (global.ntl_skip_on != 1) return 0;

var _f = 0;
if (variable_global_exists("ntl_frames")) _f = global.ntl_frames;
else if (variable_global_exists("ntl_agent_frame")) _f = global.ntl_agent_frame;
// 诊断：每 60 帧写一次 tick 现场，定位「命令生效但剧情没推进」这类问题
if ((_f % 60) == 0)
{
    ntl_log("skip", "tick f=" + string(_f) + " next=" + string(global.ntl_skip_next) + " until=" + string(global.ntl_skip_until)
        + " presses=" + string(global.ntl_skip_presses) + " still=" + string(global.ntl_skip_still)
        + " writer=" + string(instance_number(obj_writer)));
}
// 帧数上限放在最前面：与剧情指纹无关，任何时候都该优先判定
if (_f >= global.ntl_skip_until)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "达到最大帧数";
    ntl_console_log(ntl_ts("skip.done_time", [string(global.ntl_skip_presses)]));
    return 0;
}

// 状态指纹：房间号 / 剧情点 / 对话对象数 / 当前对白首行长度 / 全局实例总数
// （2026-11-17 真机第二课：krisroom con 12→20 有一段「没有 obj_writer 但剧情在推进」的过场，
//   那时前四项全不变，会导致 3 秒后被误判为停住；实例总数能捕捉到这段的对象增删）
var _sig = string(room) + "|" + string(global.plot) + "|" + string(instance_number(obj_writer));
if (variable_global_exists("msg") && is_array(global.msg))
{
    if (array_length(global.msg) > 0) _sig += "|" + string(string_length(string(global.msg[0])));
}
// 注意：不要用 instance_count()（本运行时会抛异常且被外层 catch 吞掉，导致整段 tick 失效）
if (variable_global_exists("msgno")) _sig += "|" + string(global.msgno);

// ★ 活跃判定（2026-11-17 真机修正）：对话对象自己「等着被推进」时，即使指纹不变也算活跃。
//   halt == 0  打字中 / 打字被打断，此时按 Z 会把这段文字刷到末尾
//   halt == 1  等玩家按 Z 进下一句；halt == 2 等玩家按 X 关掉当前框
//   halt == 5  内嵌选项（\\C1 / \\C2 → 4/5 号 choicer）：绝不盲按，直接停
var _busy = 0;
var _opt = 0;
if (instance_exists(obj_writer))
{
    var _w = instance_find(obj_writer, 0);
    var _wh = _w.halt;
    if (_wh == 0 || _wh == 1 || _wh == 2) _busy = 1;
    else if (_wh == 5) _opt = 1;
}
if (_sig != global.ntl_skip_sig)
{
    global.ntl_skip_sig = _sig;
    global.ntl_skip_still = 0;
}
else if (_busy == 1) global.ntl_skip_still = 0;
else global.ntl_skip_still += 1;

if (_opt == 1)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "遇到内嵌选项";
    ntl_console_log(ntl_ts("skip.done_opt", [string(global.ntl_skip_presses)]));
    return 0;
}

if (global.ntl_skip_still > 300)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "连续 5 秒没有变化";
    ntl_console_log(ntl_ts("skip.done_idle", [string(global.ntl_skip_presses)]));
    return 0;
}
// ★ 两条注入路都走（2026-11-17 真机实测教训）：
//   1) 虚拟键层（ntl_vk_down/press）：agent 开启时 ntl_kb_guard_* 先查它，
//      obj_time 靠着 keyboard_check 自己就能把 input_held[4] / input_pressed[4] 建出来
//      —— 这是实测唯一在下沉对象里 100% 有效的通路（input tap enter 就是走它）。
//   2) 直接写 global.input_pressed[4]/held[4]：obj_time 之后执行、对象顺序有利时生效，
//      agent 未开启（玩家自己敲 skipstory）时只能靠这条。
if (_f >= global.ntl_skip_next)
{
    if (!variable_global_exists("ntl_vk_down"))
    {
        global.ntl_vk_down = ds_map_create();
        global.ntl_vk_press = ds_map_create();
        global.ntl_vk_release = ds_map_create();
        global.ntl_vk_autoup = ds_map_create();
    }
    ds_map_replace(global.ntl_vk_down, "90", 1);
    ds_map_replace(global.ntl_vk_press, "90", _f);
    global.ntl_skip_release = _f + 5;
    global.input_pressed[4] = 1;
    global.input_held[4] = 1;
    global.ntl_skip_next = _f + 12;
    global.ntl_skip_presses += 1;
}
// 自己管松开：ntl_agent_autoup_tick 只在 agent 开启时跑，玩家侧没人帮我们松键
if (global.ntl_skip_release > 0 && _f >= global.ntl_skip_release)
{
    ds_map_replace(global.ntl_vk_down, "90", 0);
    ds_map_replace(global.ntl_vk_release, "90", _f);
    global.ntl_skip_release = 0;
}
return 0;
