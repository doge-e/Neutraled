/// ntl_agent_walk_tick() -- per-frame decision for walking to the target (called inside ntl_agent_tick, after btn_tick)
if (!variable_global_exists("ntl_walk_on")) return 0;
if (global.ntl_walk_on != 1) return 0;
var _poi = asset_get_index("obj_mainchara");
if (_poi < 0) { global.ntl_walk_on = 0; return 0; }
var _p = instance_find(_poi, 0);
if (_p == noone) { global.ntl_walk_on = 0; return 0; }

var _dx = global.ntl_walk_x - _p.x;
var _dy = global.ntl_walk_y - _p.y;
var _done = "";
if (abs(_dx) <= 2 && abs(_dy) <= 2) _done = "arrived";
else if (global.ntl_agent_frame >= global.ntl_walk_until) _done = "timeout";
else
{
    if (abs(_p.x - global.ntl_walk_lx) < 0.5 && abs(_p.y - global.ntl_walk_ly) < 0.5) global.ntl_walk_stuck += 1;
    else { global.ntl_walk_stuck = 0; global.ntl_walk_lx = _p.x; global.ntl_walk_ly = _p.y; }
    if (global.ntl_walk_stuck > 24) _done = "stuck";
}
if (_done != "")
{
    global.ntl_walk_on = 0;
    global.input_held[0] = 0;
    global.input_held[1] = 0;
    global.input_held[2] = 0;
    global.input_held[3] = 0;
    // Release the virtual key layer as well, otherwise the character keeps walking in the last direction
    if (variable_global_exists("ntl_vk_down"))
    {
        var _dirs0 = [40, 39, 38, 37];
        for (var _j = 0; _j < 4; _j += 1) ds_map_replace(global.ntl_vk_down, string(_dirs0[_j]), 0);
    }
    ntl_agent_append(ntl_agent_dir() + "outbox.txt",
        "[walk] " + _done + " at (" + string(floor(_p.x)) + ", " + string(floor(_p.y)) + ")"
        + " target (" + string(global.ntl_walk_x) + ", " + string(global.ntl_walk_y) + ")"
        + " in " + string(global.ntl_agent_frame - global.ntl_walk_start) + " frames");
    return 0;
}

// Four direction bits: 0=down 1=right 2=up 3=left (matching input_k in scr_controls_default)
// Writing input_held alone is not enough: obj_time's Step_1 rebuilds input_held with keyboard_check every frame
// and wipes what is written here -- measured: the character does not move at all (stuck at 246,97 for 24 frames). The virtual key layer must be written too
// (ntl_vk_down); it is only reliable when the Injector guard rewrites keyboard_check to "real key OR virtual key".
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
