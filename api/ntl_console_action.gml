/// ntl_console_action(cmd, rest) -- implementation of the action commands
var _cmd = string(argument[0]);
var _rest = (argument_count > 1) ? string(argument[1]) : "";
var _args = ntl_live_split_args(_rest);

if (_cmd == "goto")
{
    var _ch = (array_length(_args) > 0) ? real(_args[0]) : 0;
    if (_ch < 1 || _ch > 7) { ntl_console_log(ntl_t("act.goto_u")); return 0; }
    if (ntl_console_dry_block("goto", ntl_ts("dry.d_goto", [string(_ch)]))) return 0;
    ntl_console_log(ntl_tf("act.jumping", _ch));
    try { ntl_goto_chapter(_ch); } catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); }
    return 0;
}

if (_cmd == "loadmap")
{
    if (array_length(_args) == 0) { ntl_console_log(ntl_t("act.loadmap_u")); return 0; }
    // ★ Dry run: first check read-only whether the map file exists (ntl_player_test loads the map itself, so it cannot serve as validation)
    var _mpf = program_directory + "Neutraled/kristal-maps/" + _args[0] + ".map.json";
    var _mpe = file_exists(_mpf) ? ntl_t("dry.exists") : ntl_t("dry.missing");
    if (ntl_console_dry_block("loadmap", ntl_ts("dry.d_loadmap", [_args[0], _mpe]))) return 0;
    var _ok = 0;
    try { ntl_player_test(_args[0]); _ok = 1; } catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); }
    if (_ok) ntl_console_log(ntl_t("act.map_loaded"));
    return 0;
}

if (_cmd == "spawn")
{
    if (array_length(_args) == 0) { ntl_console_log(ntl_t("act.spawn_u")); return 0; }
    var _x = (array_length(_args) > 1) ? real(_args[1]) : room_width / 2;
    var _y = (array_length(_args) > 2) ? real(_args[2]) : room_height / 2;
    // ★ Dry run: do the read-only check first (does the object exist), then decide whether to really create
    var _ob2 = asset_get_index(_args[0]);
    if (_ob2 < 0 || !object_exists(_ob2))
    {
        ntl_console_log(ntl_t("out.fail") + ntl_ts("act.no_obj", [_args[0]]));
        return 0;
    }
    if (ntl_console_dry_block("spawn", ntl_ts("dry.d_spawn", [string(_x), string(_y), _args[0]]))) return 0;
    var _inst = ntl_inst_create(_args[0], _x, _y, 0);
    if (_inst == noone) ntl_console_log(ntl_t("out.fail") + ntl_ts("act.no_obj", [_args[0]]));
    else ntl_console_log(ntl_t("act.spawned") + " " + _args[0]);
    return 0;
}

if (_cmd == "destroy")
{
    // ★ Anti-footgun fix: destroy <object> used to destroy outright (possibly dozens of instances at once) with no confirmation.
    //   Now it reports the count first; really destroying requires an extra yes: destroy <object> yes
    //   (destroy in scripts/autorun also needs yes -- documented in docs/CONSOLE.md)
    if (array_length(_args) == 0) { ntl_console_log(ntl_t("act.destroy_u")); return 0; }
    var _list = ntl_inst_find(_args[0]);
    var _n = array_length(_list);
    if (_n == 0) { ntl_console_log(ntl_ts("act.no_inst", [_args[0]])); return 0; }
    // ★ Dry run: report the count only (no yes needed in a dry run -- nothing is really destroyed anyway)
    if (ntl_console_dry_block("destroy", ntl_ts("dry.d_destroy", [string(_n), _args[0]]))) return 0;
    if (array_length(_args) < 2 || string_lower(string(_args[1])) != "yes")
    {
        ntl_console_log(ntl_ts("act.destroy_cfm", [string(_n), _args[0]]));
        return 0;
    }
    for (var _i = 0; _i < _n; _i += 1) ntl_inst_destroy(_list[_i]);
    ntl_console_log(ntl_t("act.destroyed") + " " + _args[0] + " x" + string(_n));
    return 0;
}

if (_cmd == "setvar")
{
    if (array_length(_args) < 3) { ntl_console_log(ntl_t("act.setvar_u")); return 0; }
    var _list2 = ntl_inst_find(_args[0]);
    if (array_length(_list2) == 0) { ntl_console_log(ntl_ts("act.no_inst", [_args[0]])); return 0; }
    var _v = _args[2];
    if (is_real(real(_v)) && string(real(_v)) == _v) _v = real(_v);
    // ★ Dry run: also report "what the value was before" (exactly what a dry run should tell the user)
    var _oldv = ntl_t("dry.unknown");
    try { _oldv = string(variable_instance_get(_list2[0], _args[1])); } catch (e9) { _oldv = ntl_t("dry.unknown"); }
    if (ntl_console_dry_block("setvar", ntl_ts("dry.d_setvar", [_args[0] + "." + _args[1], _oldv, string(_v)]))) return 0;
    ntl_inst_set(_list2[0], _args[1], _v);
    ntl_console_log(ntl_t("act.set") + " " + _args[0] + "." + _args[1] + " = " + string(_v));
    // ★ Anti-footgun fix: changing only the first instance without saying so -- with dozens of instances of a kind the user assumes all were changed
    if (array_length(_list2) > 1) ntl_console_log(ntl_ts("act.setvar_multi", [string(array_length(_list2))]));
    return 0;
}

if (_cmd == "setflag")
{
    if (array_length(_args) < 2) { ntl_console_log(ntl_t("act.setflag_u")); return 0; }
    if (!variable_global_exists("flag")) { ntl_console_log(ntl_t("st.no_flag")); return 0; }
    var _idx = real(_args[0]);
    var _val = real(_args[1]);
    // ★ Anti-footgun fix: only saying "index out of range" without giving the valid range
    if (_idx < 0 || _idx >= array_length(global.flag)) { ntl_console_log(ntl_ts("act.idx_range2", [string(array_length(global.flag))])); return 0; }
    // ★ Dry run: report the original flag value
    if (ntl_console_dry_block("setflag", ntl_ts("dry.d_setflag", [string(_idx), string(global.flag[_idx]), string(_val)]))) return 0;
    global.flag[_idx] = _val;
    ntl_console_log("flag[" + string(_idx) + "] = " + string(_val));
    return 0;
}

if (_cmd == "screenshot")
{
    var _nm = (array_length(_args) > 0) ? _args[0] : ("ntl_cmd_" + string(current_time));
    // ★ Delayed screenshot (user suggestion): screenshot [name] [seconds] -- pushed into the delay queue used by sleep,
    //   and the queue re-runs this branch N seconds later (by then _delay == 0, so it calls screen_save directly).
    //   Purpose: capture a frame that "only appears seconds later"; during automated verification the game takes the screenshot itself and is not affected by window focus.
    var _delay = (array_length(_args) > 1) ? real(_args[1]) : 0;
    if (_delay > 0)
    {
        if (!variable_global_exists("ntl_script_queue")) global.ntl_script_queue = [];
        var _fps = 30;
        try { _fps = game_get_speed(gamespeed_fps); } catch (e0) { _fps = 30; }
        if (_fps <= 0) _fps = 30;
        var _frames = max(1, round(_delay * _fps));
        array_push(global.ntl_script_queue, [_frames, "screenshot " + _nm]);
        ntl_console_log(ntl_ts("act.shot_delayed", [string(_delay), _nm]));
        ntl_log("console", "[Delayed screenshot] " + string(_delay) + " seconds later (about " + string(_frames) + " frames) → " + _nm + ".png");
        return 0;
    }
    try { screen_save(_nm + ".png"); ntl_console_log(ntl_ts("act.shot_saved", [_nm])); }
    catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); }
    return 0;
}

return 0;