/// ntl_agent_walk_tick() —— 走到目标的每帧决策（在 ntl_agent_tick 里、btn_tick 之后调用）
if (!variable_global_exists("ntl_walk_on")) return 0;
if (global.ntl_walk_on != 1) return 0;
var _poi = asset_get_index("obj_mainchara");
if (_poi < 0) { global.ntl_walk_on = 0; return 0; }
var _p = instance_find(_poi, 0);
if (_p == noone) { global.ntl_walk_on = 0; return 0; }

var _dx = global.ntl_walk_x - _p.x;
var _dy = global.ntl_walk_y - _p.y;
var _done = "";
if (abs(_dx) <= 2 && abs(_dy) <= 2) _done = "到达";
else if (global.ntl_agent_frame >= global.ntl_walk_until) _done = "超时";
else
{
    if (abs(_p.x - global.ntl_walk_lx) < 0.5 && abs(_p.y - global.ntl_walk_ly) < 0.5) global.ntl_walk_stuck += 1;
    else { global.ntl_walk_stuck = 0; global.ntl_walk_lx = _p.x; global.ntl_walk_ly = _p.y; }
    if (global.ntl_walk_stuck > 24) _done = "卡住";
}
if (_done != "")
{
    global.ntl_walk_on = 0;
    global.input_held[0] = 0;
    global.input_held[1] = 0;
    global.input_held[2] = 0;
    global.input_held[3] = 0;
    // 同时松掉虚拟键层，否则角色会保持最后的方向继续走
    if (variable_global_exists("ntl_vk_down"))
    {
        var _dirs0 = [40, 39, 38, 37];
        for (var _j = 0; _j < 4; _j += 1) ds_map_replace(global.ntl_vk_down, string(_dirs0[_j]), 0);
    }
    ntl_agent_append(ntl_agent_dir() + "outbox.txt",
        "[walk] " + _done + " 于 (" + string(floor(_p.x)) + ", " + string(floor(_p.y)) + ")"
        + " 目标 (" + string(global.ntl_walk_x) + ", " + string(global.ntl_walk_y) + ")"
        + " 用 " + string(global.ntl_agent_frame - global.ntl_walk_start) + " 帧");
    return 0;
}

// 四个方向位：0=下 1=右 2=上 3=左（与 scr_controls_default 的 input_k 一致）
// 只写 input_held 不够：obj_time 的 Step_1 每帧用 keyboard_check 重建 input_held，
// 会把这里的写入清掉 —— 实测角色原地不动（246,97 卡 24 帧）。必须同时写虚拟键层
// ntl_vk_down，由 Injector 守卫把 keyboard_check 重写成「真实键 OR 虚拟键」才稳。
if (!variable_global_exists("ntl_vk_down")) global.ntl_vk_down = ds_map_create();
if (!variable_global_exists("ntl_vk_press")) global.ntl_vk_press = ds_map_create();
if (!variable_global_exists("ntl_vk_release")) global.ntl_vk_release = ds_map_create();
var _dirs = [40, 39, 38, 37];
global.input_held[3] = (_dx < -2) ? 1 : 0;
global.input_held[1] = (_dx >  2) ? 1 : 0;
global.input_held[2] = (_dy < -2) ? 1 : 0;
global.input_held[0] = (_dy >  2) ? 1 : 0;
for (var _i = 0; _i < 4; _i += 1)
{
    var _kk = string(_dirs[_i]);
    var _on = global.input_held[_i];
    var _prev = ds_map_find_value(global.ntl_vk_down, _kk);
    if (_on == 1)
    {
        if (_prev != 1) ds_map_replace(global.ntl_vk_press, _kk, global.ntl_agent_frame);
        ds_map_replace(global.ntl_vk_down, _kk, 1);
    }
    else if (_prev == 1)
    {
        ds_map_replace(global.ntl_vk_release, _kk, global.ntl_agent_frame);
        ds_map_replace(global.ntl_vk_down, _kk, 0);
    }
}
return 0;
