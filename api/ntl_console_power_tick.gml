/// ntl_console_power_tick() -- per-frame driver for power commands (god / single frame advance / watch)
if (!variable_global_exists("ntl_paused")) global.ntl_paused = 0;
if (!variable_global_exists("ntl_step_frames")) global.ntl_step_frames = 0;
if (!variable_global_exists("ntl_step_armed")) global.ntl_step_armed = 0;

// single frame advance while frozen -- ★ two-phase implementation (measured fix, 2026-11-15)
// the old implementation called activate_all() and deactivate_all() in the same frame: this function is called from obj_ntl_core's
// Step event (api/events/Step_1.gml:78), which runs at the end of the frame's event chain -- after activation
// no other object could run its Step that frame and the next frame was frozen again at once, so "step n" did nothing at all
// (measured: step 60 after pause, the screenshots before and after had identical md5).
// now split into two phases: odd frames only arm (armed=0 -> 1), even frames consume one frame of budget and, once the budget hits zero,
// freeze again. The cost is that advancing n frames needs n+1 frames of real time, but every frame really runs.
if (global.ntl_paused == 1 && global.ntl_step_frames > 0)
{
    if (global.ntl_step_armed == 0)
    {
        try { instance_activate_all(); global.ntl_step_armed = 1; }
        catch (e_act) { ntl_log("power", "Single-frame step: failed to activate instances " + string(e_act)); }
    }
    else
    {
        global.ntl_step_frames -= 1;
        if (global.ntl_step_frames <= 0)
        {
            try { instance_deactivate_all(true); global.ntl_step_armed = 0; }
            catch (e_deact) { ntl_log("power", "Single-frame step: failed to re-freeze " + string(e_deact)); }
        }
    }
}

// keep the speed target value (2026-11-17): see the speed branch comment in ntl_console_power.gml.
// setting it once gets reset elsewhere, so it is pushed back every frame; not touched when speed is 1 / unset.
if (variable_global_exists("ntl_speed_target") && is_real(global.ntl_speed_target) && global.ntl_speed_target > 0)
{
    try
    {
        if (game_get_speed(gamespeed_fps) != global.ntl_speed_target) game_set_speed(global.ntl_speed_target, gamespeed_fps);
    }
    catch (e_spd) { }
}

// delayed script queue (sleep in autorun): advance every frame, execute when due
if (variable_global_exists("ntl_script_queue") && array_length(global.ntl_script_queue) > 0)
{
    var _q = global.ntl_script_queue;
    var _keep2 = [];
    for (var _qi = 0; _qi < array_length(_q); _qi += 1)
    {
        var _it = _q[_qi];
        var _left2 = _it[0] - 1;
        if (_left2 <= 0)
        {
            try { ntl_console_exec(string(_it[1])); }
            catch (e)
            {
                ntl_console_log(ntl_ts("au.delay_fail", [_it[1], e]));
                // ★ defect 3 fix: the same error must go to dr-api.log -- an unattended autorun
                //   (commands after sleep N) failing only into the in-memory console leaves no trace to check.
                ntl_log("console", "[Delayed command failed] " + string(_it[1]) + " → " + string(e));
            }
        }
        else array_push(_keep2, [_left2, _it[1]]);
    }
    global.ntl_script_queue = _keep2;
}

// freeze: lock the named variables to the given values every frame (no value = record the current one on first hit and keep it)
if (variable_global_exists("ntl_freeze") && array_length(global.ntl_freeze) > 0)
{
    var _fzn = array_length(global.ntl_freeze);
    for (var _fi2 = 0; _fi2 < _fzn; _fi2 += 1)
    {
        var _fe2 = global.ntl_freeze[_fi2];
        var _sc2 = string(_fe2[0]);
        var _vr2 = string(_fe2[1]);
        var _vl2 = _fe2[2];
        try
        {
            if (_sc2 == "global")
            {
                if (variable_global_exists(_vr2))
                {
                    if (is_undefined(_vl2)) { _vl2 = variable_global_get(_vr2); global.ntl_freeze[_fi2][2] = _vl2; }
                    variable_global_set(_vr2, _vl2);
                }
            }
            else
            {
                var _oi2 = asset_get_index(_sc2);
                if (_oi2 >= 0)
                {
                    var _in2 = instance_find(_oi2, 0);
                    if (_in2 != noone && variable_instance_exists(_in2, _vr2))
                    {
                        if (is_undefined(_vl2)) { _vl2 = variable_instance_get(_in2, _vr2); global.ntl_freeze[_fi2][2] = _vl2; }
                        variable_instance_set(_in2, _vr2, _vl2);
                    }
                }
            }
        }
        catch (e)
        {
            // report only once, to avoid spamming the log every frame
            if (!variable_global_exists("ntl_freeze_err")) global.ntl_freeze_err = "";
            var _emsg = string(e);
            if (global.ntl_freeze_err != _emsg)
            {
                global.ntl_freeze_err = _emsg;
                ntl_log("power", "freeze lock failed " + _sc2 + "." + _vr2 + " → " + _emsg);
            }
        }
    }
}

// god mode: refill HP every frame
if (variable_global_exists("ntl_god") && global.ntl_god == 1)
{
    // ★ 2026-09-28 measured crash fix: this tick runs inside obj_ntl_core's Step event,
    //   so the try/catch of ntl_console_exec cannot cover it ⇒ if hp_fill throws, the game dies with a Code Error on the spot.
    //   now any error automatically turns god mode off and writes the reason to the console and dr-api.log.
    try { ntl_console_hp_fill(); }
    catch (e)
    {
        global.ntl_god = 0;
        ntl_log("power", "god: failed to top up HP every frame, god mode turned off automatically: " + string(e));
        try { ntl_console_log(ntl_ts("god.auto_off", [string(e)])); } catch (e2) {}
    }
}

// watch: write the variable values to the log every frame (no console output, to avoid spam)
if (variable_global_exists("ntl_watch") && array_length(global.ntl_watch) > 0)
{
    var _keep = [];
    var _wn = array_length(global.ntl_watch);
    for (var _i = 0; _i < _wn; _i += 1)
    {
        var _w = global.ntl_watch[_i];
        var _obj = string(_w[0]);
        var _var = string(_w[1]);
        var _left = _w[2];
        var _val = "(no instance)";
        var _oi = asset_get_index(_obj);
        if (_oi >= 0)
        {
            var _inst = instance_find(_oi, 0);
            if (_inst != noone)
            {
                if (variable_instance_exists(_inst, _var)) _val = string(variable_instance_get(_inst, _var));
                else _val = "(no such variable)";
            }
        }
        ntl_log("watch", _obj + "." + _var + " = " + _val + "   remaining " + string(_left) + " frames");
        _left -= 1;
        if (_left > 0) array_push(_keep, [_obj, _var, _left]);
    }
    global.ntl_watch = _keep;
}

// the "skip story" engine (skipstory command): driven every frame, see api/ntl_skip_story.gml
try { ntl_skip_story("tick"); } catch (e_skip) {
    if (!variable_global_exists("ntl_skip_err_n")) global.ntl_skip_err_n = 0;
    global.ntl_skip_err_n += 1;
    if (global.ntl_skip_err_n <= 3) ntl_log("skip", "tick threw: " + string(e_skip));
}

// automatic story snapshot capture (one per new room, applied by warp): see api/ntl_snap.gml
try { ntl_snap("tick"); } catch (e_snap) { }

return 0;
