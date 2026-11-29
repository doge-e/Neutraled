/// ntl_agent_walk(args) - walk to the target coordinates (one command covers the whole trip; the outside no longer closes the loop frame by frame)
/// Usage: walk <x> <y> [max frames] | walk stop | walk status
/// How it works: read the player coordinates every frame and write the four direction bits of global.input_held directly (overwriting after obj_time rebuilds them,
///       the same timing as ntl_agent_btn_tick); it stops automatically on arrival / stuck / timeout and writes to the outbox.
/// Why not input down/up: one external closed-loop round takes 0.6s and covers only 20-40px; here one RTT covers the whole trip.

if (!variable_global_exists("ntl_walk_on"))
{
    global.ntl_walk_on = 0;
    global.ntl_walk_x = 0;
    global.ntl_walk_y = 0;
    global.ntl_walk_until = 0;
    global.ntl_walk_stuck = 0;
    global.ntl_walk_lx = 0;
    global.ntl_walk_ly = 0;
    global.ntl_walk_start = 0;
}
var _raw = string_trim(string(argument[0]));
var _sub = string_lower(_raw);

if (_sub == "stop")
{
    global.ntl_walk_on = 0;
    global.input_held[0] = 0;
    global.input_held[1] = 0;
    global.input_held[2] = 0;
    global.input_held[3] = 0;
    return "[walk] 已停止（停在 " + string(global.ntl_walk_lx) + ", " + string(global.ntl_walk_ly) + "）";
}
if (_sub == "status")
{
    return "[walk] on=" + string(global.ntl_walk_on) + " 目标=(" + string(global.ntl_walk_x) + ", " + string(global.ntl_walk_y)
        + ") 上次停在=(" + string(global.ntl_walk_lx) + ", " + string(global.ntl_walk_ly) + ")"
        + " 剩余帧=" + string(max(0, global.ntl_walk_until - global.ntl_agent_frame))
        + " 卡住计=" + string(global.ntl_walk_stuck);
}
if (_raw == "") return "[walk] 用法: walk <x> <y> [最多帧数] | walk stop | walk status";

var _a = ntl_live_split_args(_raw);
if (array_length(_a) < 2) return "[walk] 用法: walk <x> <y> [最多帧数]";
var _poi = asset_get_index("obj_mainchara");
if (_poi < 0) return "[walk] 找不到 obj_mainchara";
var _p = instance_find(_poi, 0);
if (_p == noone) return "[walk] 玩家实例不存在（当前房间没有 obj_mainchara）";

global.ntl_walk_x = real(string(_a[0]));
global.ntl_walk_y = real(string(_a[1]));
var _maxf = 900;
if (array_length(_a) >= 3) _maxf = max(30, floor(real(string(_a[2]))));
global.ntl_walk_until = global.ntl_agent_frame + _maxf;
global.ntl_walk_stuck = 0;
global.ntl_walk_lx = _p.x;
global.ntl_walk_ly = _p.y;
global.ntl_walk_start = global.ntl_agent_frame;
global.ntl_walk_on = 1;
return "[walk] 开始 (" + string(floor(_p.x)) + ", " + string(floor(_p.y)) + ") -> ("
    + string(global.ntl_walk_x) + ", " + string(global.ntl_walk_y) + ")，上限 " + string(_maxf) + " 帧";
