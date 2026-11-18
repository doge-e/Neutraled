/// ntl_agent_cmd(line) —— 执行一条 agent 命令，返回控制台新增文本（可能多行）
/// 分派策略：agent 专有命令（state/input/agent）先吃掉，其余全部转 ntl_console_exec
/// —— 这样 agent 天然获得 64 条内置命令 + mod 注册命令的全部能力。
var _line = string_trim(string(argument[0]));
if (_line == "") return "";

if (_line == "state" || _line == "snapshot")
{
    // 注意：状态生成里读的是任意全局变量，类型意外（数组转 real）会直接抛异常 —— 必须在这里兜住，
    // 否则 ntl_agent_consume 的整批命令都会中断（表现为 outbox 完全没这条 seq 的记录）。
    var _ok = 0;
    try { _ok = ntl_agent_write_state(); }
    catch (e_state) { return "[agent] 状态生成异常: " + string(e_state); }
    return (_ok == 1) ? "[agent] 状态已写入 state.json" : "[agent] 状态写入失败（目录不可写？）";
}
if (_line == "agent off")
{
    global.ntl_agent_on = 0;
    global.ntl_agent_exclusive = 0;
    return "[agent] 已关闭（mode.flag 仍存在，下一轮会被重新打开；要彻底关闭请删 mode.flag）";
}
if (string_copy(_line, 1, 6) == "input ") return ntl_agent_input(string_delete(_line, 1, 6));

// btn press|hold|release|tap <index> [frames]：直接写原版输入抽象层（global.input_pressed/held/released）
// 这是唯一 100% 可靠的原版输入注入点：obj_time 每帧扫键盘后填这三张表，所有 button1_p/button2_h/button3_p 都读它们
if (string_copy(_line, 1, 4) == "btn ")
{
    var _ba = ntl_live_split_args(string_delete(_line, 1, 4));
    if (array_length(_ba) < 2) return "[btn] 用法: btn press|hold|release|tap <index> [frames]（index: button1=4/7, button2=5/8, button3=6/9）";
    var _bop = string_lower(string(_ba[0]));
    var _bix = real(string(_ba[1]));
    if (array_length(_ba) >= 3) return ntl_agent_btn(_bop, _bix, real(string(_ba[2])));
    return ntl_agent_btn(_bop, _bix);
}

// probe <键名>：诊断用 —— 一次列出虚拟键与真实键的四种状态，用来判断注入到底有没有被游戏看到
if (string_copy(_line, 1, 5) == "probe")
{
    var _arg = string_trim(string_delete(_line, 1, 5));
    if (_arg == "") _arg = "z";
    var _vk = ntl_agent_vk(_arg);
    if (_vk < 0) return "[probe] 未知键: " + _arg;
    var _po = "[probe] " + _arg + " vk=" + string(_vk);
    _po += " virt_down=" + string(ntl_agent_vk_down(_vk));
    _po += " virt_press=" + string(ntl_agent_vk_pressed(_vk));
    _po += " real_down=" + string(keyboard_check(_vk));
    _po += " real_press=" + string(keyboard_check_pressed(_vk));
    _po += " frame=" + string(global.ntl_agent_frame);
    _po += " guard_calls=" + string(variable_global_exists("ntl_guard_calls") ? global.ntl_guard_calls : -1);
    _po += " guard_hits=" + string(variable_global_exists("ntl_guard_hits") ? global.ntl_guard_hits : -1);
    _po += " adv_n=" + string(variable_global_exists("ntl_agent_adv_n") ? global.ntl_agent_adv_n : -1);
    _po += " adv_ticks=" + string(variable_global_exists("ntl_agent_adv_ticks") ? global.ntl_agent_adv_ticks : -1);
    _po += " adv_next=" + string(variable_global_exists("ntl_agent_adv_next") ? global.ntl_agent_adv_next : -1);
    _po += " agent_on=" + string(variable_global_exists("ntl_agent_on") ? global.ntl_agent_on : -1);
    return _po;
}

// shot <名字>：让游戏自己截图（存到 program_directory/Neutraled/shots/），agent 侧可直接读图
if (string_copy(_line, 1, 4) == "shot")
{
    var _sn = string_trim(string_delete(_line, 1, 4));
    if (_sn == "") _sn = "agent-" + string(global.ntl_agent_frame);
    try { ntl_screenshot(_sn); }
    catch (e_shot) { return "[shot] 截图异常: " + string(e_shot); }
    return "[shot] " + _sn;
}

// skip：原版剧情快进 —— 原版键位是 button2（X/Shift 按住），但要求 ALREADY=1（二周目）
// 且 SKIPBUFFER<0（每帧 -1）。这里直接把这两个前置条件抹平，让 button2 hold 立刻生效。
// skip：跳过剧情（不是快进）。快进是原版自带的：按住 C/Ctrl（flag[10]==1 时 obj_writer 会
// 自动连发 Z+X 加速打字，见 dump/ch1/objects/obj_writer.gml:194-212）。这里的 skip 替玩家
// 一路按 Z，直到整段过场连续 3 秒没有任何变化才停 —— 实现见 api/ntl_skip_story.gml。
if (_line == "skip" || string_copy(_line, 1, 5) == "skip ")
{
    var _ss = string_trim(string_delete(_line, 1, 5));
    if (string_lower(_ss) == "off" || _ss == "0")
    {
        ntl_skip_story("stop");
        return "[skip] 已停止";
    }
    var _sm = 1800;
    if (_ss != "")
    {
        var _sv = real(_ss);
        if (is_real(_sv) && _sv > 0) _sm = min(36000, floor(_sv));
    }
    ntl_skip_story("start", _sm);
    return "[skip] 开始跳过剧情（最多 " + string(_sm) + " 帧；连续 3 秒无变化自动停；skip off 可手动停）";
}

// fastfwd：把当前所有实例的事件定时器 alarm[4] 压到 1 帧（DEVICE_CONTACT 等状态机靠它推进）
if (_line == "fastfwd")
{
    var _na = 0;
    with (all)
    {
        for (var _ai = 0; _ai < 12; _ai += 1)
        {
            if (alarm[_ai] > 1) { alarm[_ai] = 1; _na += 1; }
        }
    }
    return "[fastfwd] 已压缩 " + string(_na) + " 个 alarm（全部实例 0..11）";
}

// fastfwd on|off：每帧自动压 alarm（持续快进，直到关闭）
if (string_copy(_line, 1, 8) == "fastfwd ")
{
    var _fa = string_lower(string_trim(string_delete(_line, 1, 8)));
    global.ntl_ff_auto = (_fa == "on") ? 1 : 0;
    return "[fastfwd] 每帧自动压 alarm = " + string(global.ntl_ff_auto);
}

// walk <x> <y> [最多帧数]：走到目标坐标（一次命令走完全程，外部不再逐帧闭环）
if (string_copy(_line, 1, 5) == "walk ") return ntl_agent_walk(string_delete(_line, 1, 5));
if (_line == "walk") return ntl_agent_walk("status");

// instances：把当前房间全部实例写成 instances.json（P4 房间巡检用）
if (_line == "instances") return ntl_agent_instances();

// battleinfo：导出当前战斗的敌人槽真实属性（MER 修复的真机验收判据）
if (_line == "battleinfo") return ntl_agent_battle();

// rooms：枚举 data.win 里所有 room，写 rooms.json（P4 全量巡检的第一步）
if (_line == "rooms") return ntl_agent_rooms();

// tp <x> <y>：把玩家（obj_mainchara）传送到指定坐标（P4 交互触发用：先 tp 到目标身边再 tap z）
if (string_copy(_line, 1, 3) == "tp ")
{
    var _targs = ntl_live_split_args(string_delete(_line, 1, 3));
    if (array_length(_targs) < 2) return "[tp] 用法: tp <x> <y>";
    var _poi = asset_get_index("obj_mainchara");
    if (_poi < 0) return "[tp] 找不到 obj_mainchara";
    var _pinst2 = instance_find(_poi, 0);
    if (_pinst2 == noone) return "[tp] 玩家实例不存在（当前房间没有 obj_mainchara）";
    var _tx = real(_targs[0]);
    var _ty = real(_targs[1]);
    with (_pinst2) { x = _tx; y = _ty; }
    return "[tp] player -> (" + string(_tx) + ", " + string(_ty) + ")";
}

if (!variable_global_exists("ntl_console_lines")) global.ntl_console_lines = ds_list_create();
var _before = ds_list_size(global.ntl_console_lines);
try { ntl_console_exec(_line); }
catch (e_cmd) { return "[agent] 执行异常: " + string(e_cmd); }
var _after = ds_list_size(global.ntl_console_lines);
var _out = "";
for (var _i = _before; _i < _after; _i += 1)
{
    if (_i > _before) _out += chr(10);
    _out += string(ds_list_find_value(global.ntl_console_lines, _i));
}
return _out;
