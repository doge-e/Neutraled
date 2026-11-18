/// ntl_agent_tick() —— Agent 模式主循环（每帧，Step_1 最前面调用）
/// 设计要点：
///  - mode.flag 存在 = agent 接管；删除即退出（15 帧检查一次，避免每帧 file_exists）
///  - 默认独占：真实键全部吞掉，只有虚拟键生效（玩家无法操作游戏）
///  - F12 手动交还/收回（边沿检测用 keyboard_check_direct，绕开 console 守卫）
///  - 心跳：agent 每 500ms 改写 heartbeat.txt；30 秒无变化自动解除独占（防 agent 崩溃把玩家锁死）
///  - inbox 每 3 帧轮询（20Hz）；state 每 60 帧写一次（1Hz）

if (!variable_global_exists("ntl_agent_frame"))
{
    global.ntl_agent_frame = 0;
    global.ntl_agent_boot = string(floor(random(1) * 100000000));
    global.ntl_agent_on = 0;
    global.ntl_agent_exclusive = 0;
    global.ntl_agent_in_seq = 0;
    global.ntl_agent_hb_data = "<none>";
    global.ntl_agent_hb_time = date_current_datetime();
    global.ntl_agent_f12_last = 0;
    global.ntl_agent_f12_hold = 0;   // 1 = 玩家按 F12 主动交还（心跳恢复也不自动收回）
    global.ntl_agent_inbox_last = "<init>";
    global.ntl_guard_calls = 0;   // 诊断：guard 被游戏调用的次数
    global.ntl_guard_hits = 0;    // 诊断：其中虚拟键命中（返回 true）的次数
    global.ntl_vk_rep_vk = -1;    // input repeat：自动连按的键（-1 = 未启用）
    global.ntl_vk_rep_until = 0;
    global.ntl_vk_rep_hold = 4;
    global.ntl_vk_rep_gap = 12;
}
if (!variable_global_exists("ntl_vk_down"))
{
    global.ntl_vk_down = ds_map_create();
    global.ntl_vk_press = ds_map_create();
    global.ntl_vk_release = ds_map_create();
    global.ntl_vk_autoup = ds_map_create();
}
global.ntl_agent_frame += 1;
var _f = global.ntl_agent_frame;
var _dir = ntl_agent_dir();

// ---------- 开关（15 帧检查一次）----------
if ((_f mod 15) == 1)
{
    var _want = file_exists(_dir + "mode.flag") ? 1 : 0;
    if (_want != global.ntl_agent_on)
    {
        global.ntl_agent_on = _want;
        if (_want == 1)
        {
            global.ntl_agent_exclusive = 1;
            global.ntl_agent_hb_time = date_current_datetime();
            global.ntl_agent_hb_data = "<none>";
            // ★ 关键：把 inbox_last 设成「当前 inbox 的内容」而不是空串 —— 否则重启后
            //   上一次运行残留的命令会被新进程重放（实测：崩溃后重启立即重放旧 warp
            //   → 直接再次 Code Error，永久起不来）。只有后续新增内容才执行。
            global.ntl_agent_inbox_last = ntl_agent_read(_dir + "inbox.txt");
            ntl_agent_append(_dir + "event.log", "on @" + string(_f) + " boot=" + global.ntl_agent_boot);
        }
        else
        {
            global.ntl_agent_exclusive = 0;
            ntl_agent_append(_dir + "event.log", "off @" + string(_f));
        }
    }
}

// ---------- F12 交还/收回（每帧）----------
if (global.ntl_agent_on == 1)
{
    var _f12 = keyboard_check_direct(vk_f12) ? 1 : 0;
    if (_f12 == 1 && global.ntl_agent_f12_last == 0)
    {
        global.ntl_agent_exclusive = (global.ntl_agent_exclusive == 1) ? 0 : 1;
        global.ntl_agent_f12_hold = (global.ntl_agent_exclusive == 1) ? 0 : 1;
        ntl_agent_append(_dir + "event.log", "f12 -> exclusive=" + string(global.ntl_agent_exclusive) + " @" + string(_f));
        keyboard_clear(vk_f12);
    }
    global.ntl_agent_f12_last = _f12;
}

// ---------- 心跳（30 帧一次）----------
if (global.ntl_agent_on == 1 && (_f mod 30) == 7)
{
    var _hb = ntl_agent_read(_dir + "heartbeat.txt");
    if (_hb != "" && _hb != global.ntl_agent_hb_data)
    {
        global.ntl_agent_hb_data = _hb;
        global.ntl_agent_hb_time = date_current_datetime();
        // ★ 心跳恢复 + 处于「超时掉线」（不是玩家按 F12 主动交还）→ 自动重新接管。
        //   原来只有 F12 一条恢复路径，而注入的 F12 事件 keyboard_check_direct 看不到，
        //   自动化场景下一旦超时就是永久失控制，只能重启游戏。
        if (global.ntl_agent_exclusive == 0 && global.ntl_agent_f12_hold == 0)
        {
            global.ntl_agent_exclusive = 1;
            ntl_agent_append(_dir + "event.log", "heartbeat resumed -> exclusive=1 @" + string(_f));
        }
    }
    else
    {
        var _idle = (date_current_datetime() - global.ntl_agent_hb_time) * 86400;
        if (_idle > 30 && global.ntl_agent_exclusive == 1)
        {
            global.ntl_agent_exclusive = 0;
            global.ntl_agent_f12_hold = 0;
            ntl_agent_append(_dir + "event.log", "heartbeat timeout 30s -> exclusive=0 @" + string(_f));
        }
    }
}

// ---------- inbox（3 帧一次；按**内容**去重，不用 file_size 做闸门）----------
// ★ 不能用 file_size 判断"文件变了没有"：GM 的 file_size 对绝对路径可能返回 -1，
//   而初值也是 -1 ⇒ 永远相等 ⇒ 通道静默不通（第一次实现就这样，outbox 一直空）。
if (global.ntl_agent_on == 1 && (_f mod 3) == 0)
{
    var _inbox = ntl_agent_read(_dir + "inbox.txt");
    if (_inbox != "" && _inbox != global.ntl_agent_inbox_last)
    {
        global.ntl_agent_inbox_last = _inbox;
        ntl_agent_consume(_inbox);
    }
}

// ---------- advance：每 period 帧自动产生一次按键边沿（高速推进对话）----------
if (!variable_global_exists("ntl_agent_adv_n")) global.ntl_agent_adv_n = 0;
if (!variable_global_exists("ntl_agent_adv_vk")) global.ntl_agent_adv_vk = 90;
if (!variable_global_exists("ntl_agent_adv_next")) global.ntl_agent_adv_next = 0;
if (!variable_global_exists("ntl_agent_adv_period")) global.ntl_agent_adv_period = 20;
if (!variable_global_exists("ntl_agent_adv_ticks")) global.ntl_agent_adv_ticks = 0;
if (global.ntl_agent_adv_n > 0 && _f >= global.ntl_agent_adv_next)
{
    var _advk = string(global.ntl_agent_adv_vk);
    ds_map_replace(global.ntl_vk_down, _advk, 1);
    ds_map_replace(global.ntl_vk_press, _advk, _f);
    ds_map_replace(global.ntl_vk_autoup, _advk, _f + 6);
    global.ntl_agent_adv_n -= 1;
    global.ntl_agent_adv_next = _f + global.ntl_agent_adv_period;
    global.ntl_agent_adv_ticks += 1;
}

// ---------- tap 自动松开（每帧）----------
if (global.ntl_agent_on == 1) ntl_agent_autoup_tick();

// ---------- 原版输入层注入维持（每帧，必须晚于 obj_time 的清零）----------
if (global.ntl_agent_on == 1) ntl_agent_btn_tick();

// ---------- walk 原语（每帧决策，必须在 btn_tick 之后才能覆盖方向位）----------
if (global.ntl_agent_on == 1) ntl_agent_walk_tick();

// ---------- 持续快进（fastfwd on）：每帧把所有实例的 alarm 压到 1 ----------
if (!variable_global_exists("ntl_ff_auto")) global.ntl_ff_auto = 0;
if (global.ntl_agent_on == 1 && global.ntl_ff_auto == 1)
{
    with (all)
    {
        for (var _fi = 0; _fi < 12; _fi += 1)
        {
            if (alarm[_fi] > 2) alarm[_fi] = 2;
        }
    }
}

// ---------- 状态快照（60 帧一次）----------
if (global.ntl_agent_on == 1 && (_f mod 60) == 10) ntl_agent_write_state();
return 0;
