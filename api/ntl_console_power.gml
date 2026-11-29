/// ntl_console_power(cmd, rest) - dispatch of power commands (player-facing + developer-facing)
/// Returns 1 = handled (the caller returns immediately)
///
/// Player-facing: speed game speed / warp jump straight to a room / hp hit points / god invincibility
/// Developer-facing: pause resume step single frame / dump room snapshot / watch variable tracing / crash crash-isolation self-test / autorun script
var _cmd = string(argument[0]);
var _rest = (argument_count > 1) ? string(argument[1]) : "";
var _args = ntl_live_split_args(_rest);

// ==================== Player-facing ====================

// ---- speed [multiplier]: game speed multiplier (0.25 ~ 8; speed 1 = restore) ----
if (_cmd == "speed")
{
    if (!variable_global_exists("ntl_speed_orig")) global.ntl_speed_orig = game_get_speed(gamespeed_fps);
    var _cur = game_get_speed(gamespeed_fps);
    if (array_length(_args) == 0)
    {
        ntl_console_log(ntl_ts("speed.cur", [string(_cur), string(global.ntl_speed_orig)]));
        ntl_console_log(ntl_t("speed.u"));
        return 1;
    }
    var _mul = real(_args[0]);
    if (_mul <= 0)
    {
        ntl_console_log(ntl_t("out.fail") + ntl_t("speed.bad"));
        return 1;
    }
    if (_mul > 8) _mul = 8;
    if (_mul < 0.25) _mul = 0.25;
    var _fps = max(1, round(global.ntl_speed_orig * _mul));
    try
    {
        game_set_speed(_fps, gamespeed_fps);
        // ★ Fixed after real testing on 2026-11-17: setting it once is not enough - in testing, after speed 2 (reported 120) game_get_speed still returned 60,
        //   which means something else resets fps to its old value after this frame (the 60 FPS diff layer / room switches both do).
        //   So the target value is recorded and ntl_console_power_tick enforces it every frame; it is cleared on speed 1.
        global.ntl_speed_target = _fps;
        if (_mul == 1) global.ntl_speed_target = 0;
        ntl_console_log(ntl_ts("speed.ok", [string(_mul), string(_cur), string(_fps)]));
    }
    catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); }
    return 1;
}

// ---- warp <room name> [raw]: jump straight to a room (by default the room's story snapshot is applied first) ----
// ★ Why not a bare room_goto: warp does not replay story initialization, and room objects read
//   global.plot / global.flag[] in Create/Step, so stale values give an empty scene or even a Code Error. Snapshots are captured on a real machine by ntl_snap,
//   and are applied before warp; warp <room> raw skips this step (keeping the old plain-jump behavior).
if (_cmd == "warp")
{
    if (array_length(_args) == 0) { ntl_console_log(ntl_t("warp.u")); return 1; }
    var _rn = _args[0];
    var _rid = asset_get_index(_rn);
    if (_rid < 0 || !room_exists(_rid))
    {
        ntl_console_log(ntl_t("out.fail") + ntl_ts("warp.no", [_rn]));
        return 1;
    }
    var _raw = 0;
    if (array_length(_args) > 1 && string_lower(string_trim(_args[1])) == "raw") _raw = 1;
    // ★ Dry run: only report which room it would jump to (including the current room number)
    if (ntl_console_dry_block("warp", ntl_ts("dry.d_warp", [_rn, string(_rid), string(room)]))) return 1;
    if (_raw == 0)
    {
        var _got = 0;
        try { _got = ntl_snap("applyroom", string(_rid)); } catch (e_sn) { _got = 0; }
        if (_got == 1) ntl_console_log(ntl_ts("warp.snap", [string(_rid)]));
        else ntl_console_log(ntl_t("warp.nosnap"));
    }
    ntl_console_log(ntl_ts("warp.ok", [_rn, string(_rid)]));
    try { room_goto(_rid); } catch (e) { ntl_console_log(ntl_ts("warp.roomfail", [e])); }
    return 1;
}

// ---- snap: story snapshot (save / apply / auto-capture) ----
// User-facing: warping to a room whose story was skipped no longer leaves it "viewable but unplayable".
// Snapshot contents = ntl_agent_state() (plot / full flags table / party / items), see api/ntl_snap.gml.
if (_cmd == "snap")
{
    var _s1 = "";
    var _s2 = "";
    if (array_length(_args) > 0) _s1 = string_lower(string_trim(_args[0]));
    if (array_length(_args) > 1) _s2 = string_trim(_args[1]);
    if (_s1 == "list")
    {
        var _ls = ntl_snap("list");
        if (_ls == "") _ls = "(empty)";
        ntl_console_log(ntl_ts("snap.list", [_ls]));
        return 1;
    }
    if (_s1 == "load")
    {
        if (_s2 == "") { ntl_console_log(ntl_t("snap.u")); return 1; }
        var _ln = ntl_snap("load", _s2);
        if (_ln > 0) ntl_console_log(ntl_ts("snap.loaded", [_s2, string(_ln)]));
        else ntl_console_log(ntl_t("snap.noload") + _s2);
        return 1;
    }
    if (_s1 == "restore" || _s1 == "resume" || _s1 == "goto")
    {
        if (_s2 == "") { ntl_console_log(ntl_t("snap.u")); return 1; }
        var _rs = ntl_snap("restore", _s2);
        if (_rs == 1) ntl_console_log(ntl_ts("snap.restored", [_s2]));
        else ntl_console_log(ntl_t("snap.norestore") + _s2);
        return 1;
    }
    if (_s1 == "status")
    {
        var _stS = ntl_snap("status");
        ntl_console_log(ntl_ts("snap.status", [(_stS == 1 ? "on" : "off"), string(global.ntl_snap_last), string(room)]));
        return 1;
    }
    if (_s1 == "auto")
    {
        var _ao = ntl_snap("auto", (_s2 == "" ? "on" : _s2));
        ntl_console_log(ntl_ts("snap.auto", [(_ao == 1 ? "on" : "off")]));
        return 1;
    }
    var _tagS = (_s1 == "save") ? _s2 : _s1;
    var _okS = ntl_snap("save", _tagS);
    if (_okS == 1)
    {
        if (_tagS == "") _tagS = "room_" + string(room);
        ntl_console_log(ntl_ts("snap.saved", [_tagS]));
    }
    else ntl_console_log(ntl_t("snap.savefail"));
    return 1;
}

// ---- skipstory [frames] / skipstory off: skip story (auto-press Z through a whole cutscene) ----
// ★ How this divides work with vanilla: vanilla's "hold C/Ctrl to fast-forward" speeds up the typewriter + auto-fires (obj_writer.gml:194-212),
//   but every line still needs a confirm press; this command presses Z for the player all the way until the story shows no change for 3 consecutive seconds.
if (_cmd == "skipstory")
{
    var _sa = string_lower(string_trim(_rest));
    if (_sa == "off" || _sa == "stop" || _sa == "0")
    {
        ntl_skip_story("stop");
        ntl_console_log(ntl_t("skip.off"));
        return 1;
    }
    var _maxf = 1800;
    if (_sa != "")
    {
        var _mv2 = real(_sa);
        if (is_real(_mv2) && _mv2 > 0) _maxf = min(36000, floor(_mv2));
    }
    ntl_skip_story("start", _maxf);
    ntl_console_log(ntl_ts("skip.on", [string(_maxf)]));
    return 1;
}

// ---- hp [value]: show/set player HP (best-effort: automatically finds common HP variables) ----
if (_cmd == "hp")
{
    var _m = ntl_console_hp_find();
    if (!is_real(_m) || _m == -1)
    {
        ntl_console_log(ntl_t("out.fail") + ntl_t("hp.no"));
        ntl_console_log(ntl_t("hp.hint"));
        return 1;
    }
    var _cur = ntl_console_hp_get();
    if (array_length(_args) == 0)
    {
        ntl_console_log(ntl_ts("hp.cur", [string(_cur), string(ds_map_find_value(_m, "where"))]));
        return 1;
    }
    var _v = real(_args[0]);
    if (_v < 0) _v = 0;
    ntl_console_hp_set(_v);
    ntl_console_log("HP: " + string(_cur) + " -> " + string(_v));
    return 1;
}

// ---- god: invincibility toggle (tops HP up every frame) ----
if (_cmd == "god")
{
    if (!variable_global_exists("ntl_god")) global.ntl_god = 0;
    if (global.ntl_god == 0)
    {
        var _m2 = ntl_console_hp_find();
        if (!is_real(_m2) || _m2 == -1)
        {
            ntl_console_log(ntl_t("out.fail") + ntl_t("god.no"));
            return 1;
        }
        global.ntl_god = 1;
        global.ntl_god_where = string(ds_map_find_value(_m2, "where"));
        ntl_console_log(ntl_ts("god.on", [global.ntl_god_where]));
    }
    else
    {
        global.ntl_god = 0;
        ntl_console_log(ntl_t("god.off"));
    }
    return 1;
}

// ==================== Developer-facing ====================

// ---- pause / resume: freeze / resume game logic ----
if (_cmd == "pause")
{
    global.ntl_paused = 1;
    global.ntl_step_frames = 0;
    global.ntl_step_armed = 0;
    try { instance_deactivate_all(true); } catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); return 1; }
    ntl_console_log(ntl_t("pause.ok"));
    return 1;
}
if (_cmd == "resume")
{
    global.ntl_paused = 0;
    global.ntl_step_frames = 0;
    global.ntl_step_armed = 0;
    try { instance_activate_all(); } catch (e) { ntl_console_log(ntl_t("out.fail") + string(e)); return 1; }
    ntl_console_log(ntl_t("resume.ok"));
    return 1;
}
// ---- step [n]: advance n frames while frozen ----
if (_cmd == "step")
{
    var _n = (array_length(_args) > 0) ? max(1, floor(real(_args[0]))) : 1;
    if (_n > 600) _n = 600;
    global.ntl_paused = 1;
    global.ntl_step_frames = _n;
    global.ntl_step_armed = 0;   // Two-phase advance: the next frame activates first, and only the frame after that actually runs
    ntl_console_log(ntl_ts("step.ok", [string(_n)]));
    return 1;
}

// ---- dump [name]: export the current room snapshot to Neutraled/logs/ ----
if (_cmd == "dump")
{
    var _nm = (array_length(_args) > 0) ? _args[0] : ("room-" + string(room));
    // ★ UX fix: it used to print a relative path (Neutraled/logs/...) and users had no idea where the file was; now it prints an absolute path.
    var _path = program_directory + "Neutraled/logs/dump-" + _nm + ".txt";
    ntl_ensure_dir(_path);
    var _out = ntl_t("dump.title") + "\n";
    _out += ntl_ts("dump.room", [room_get_name(room), string(room)]) + "\n";
    _out += ntl_ts("dump.size", [string(room_width), string(room_height)]) + "\n";
    _out += ntl_ts("dump.inst", [string(instance_count)]) + "\n\n";
    var _cnt = 0;
    for (var _i = 0; _i < instance_count; _i += 1)
    {
        var _in = instance_find(all, _i);
        if (_in == noone) continue;
        _out += object_get_name(_in.object_index) + "  x=" + string(round(_in.x)) + " y=" + string(round(_in.y)) + "  id=" + string(_in.id) + "\n";
        _cnt += 1;
    }
    var _ok = 0;
    try
    {
        var _f = file_text_open_write(_path);
        file_text_write_string(_f, _out);
        file_text_close(_f);
        _ok = 1;
    }
    catch (e) { ntl_console_log(ntl_t("out.fail") + ntl_ts("dump.err", [string(e)])); }
    if (_ok) ntl_console_log(ntl_ts("dump.ok", [_path, string(_cnt)]));
    return 1;
}

// ---- watch <object> <variable> [frames] / watch clear: trace a variable frame by frame into the log ----
if (_cmd == "watch")
{
    if (!variable_global_exists("ntl_watch")) global.ntl_watch = [];
    if (array_length(_args) == 0 || _args[0] == "list")
    {
        ntl_console_log(ntl_ts("watch.head", [string(array_length(global.ntl_watch))]));
        for (var _wi = 0; _wi < array_length(global.ntl_watch); _wi += 1)
        {
            var _w = global.ntl_watch[_wi];
            ntl_console_log(ntl_ts("watch.line", [string(_w[0]), string(_w[1]), string(_w[2])]));
        }
        ntl_console_log(ntl_t("watch.u"));
        return 1;
    }
    if (_args[0] == "clear") { global.ntl_watch = []; ntl_console_log(ntl_t("watch.cleared")); return 1; }
    if (array_length(_args) < 2) { ntl_console_log(ntl_t("watch.u2")); return 1; }
    var _frames = (array_length(_args) > 2) ? max(1, floor(real(_args[2]))) : 60;
    array_push(global.ntl_watch, [_args[0], _args[1], _frames]);
    ntl_console_log(ntl_ts("watch.start", [_args[0], _args[1], string(_frames)]));
    return 1;
}

// ---- crash [yes|1|2|3]: deliberately trigger a run time error to verify crash isolation ----
if (_cmd == "crash")
{
    // ★ UX fix: typing just "crash" used to **crash the game immediately** (default kind=1) with no confirmation at all.
    //   Now: "crash" alone only prints a confirmation prompt; only crash yes or crash 1|2|3 actually triggers it.
    if (array_length(_args) == 0)
    {
        ntl_console_log(ntl_t("crash.confirm"));
        return 1;
    }
    var _kind = 1;
    if (string_lower(string(_args[0])) != "yes") _kind = floor(real(_args[0]));
    if (_kind != 1 && _kind != 2 && _kind != 3) _kind = 1;
    ntl_console_log(ntl_t("out.dev") + ntl_ts("crash.dev", [string(_kind)]));
    ntl_log("crash", "console crash test kind=" + string(_kind));
    if (_kind == 2)
    {
        var _arr = [];
        var _bad = _arr[99];
        ntl_console_log(ntl_t("crash.unreachable") + string(_bad));
    }
    else if (_kind == 3)
    {
        var _badid = asset_get_index("__ntl_no_such_object__");
        instance_create_depth(0, 0, 0, _badid);
    }
    else
    {
        var _m3 = -12345;
        ds_map_find_value(_m3, "boom");
    }
    return 1;
}

// ---- freeze <object|global> <variable> [value]: lock a variable to a value every frame (no value = lock the current value) ----
//   More general than hp/god: it doesn't rely on guessing the game's internal naming - know the variable name and you can lock it (HP, position, timers, flags all work)
if (_cmd == "freeze")
{
    if (!variable_global_exists("ntl_freeze")) global.ntl_freeze = [];
    if (array_length(_args) == 0 || _args[0] == "list")
    {
        ntl_console_log(ntl_ts("freeze.head", [string(array_length(global.ntl_freeze))]));
        for (var _fi = 0; _fi < array_length(global.ntl_freeze); _fi += 1)
        {
            var _fe = global.ntl_freeze[_fi];
            ntl_console_log("  " + string(_fe[0]) + "." + string(_fe[1]) + " = " + ((is_undefined(_fe[2])) ? ntl_t("freeze.cur") : string(_fe[2])));
        }
        ntl_console_log(ntl_t("freeze.u"));
        return 1;
    }
    if (_args[0] == "clear") { global.ntl_freeze = []; ntl_console_log(ntl_t("freeze.cleared")); return 1; }
    if (array_length(_args) < 2) { ntl_console_log(ntl_t("freeze.u2")); return 1; }
    var _fscope = _args[0];
    var _fvar = _args[1];
    var _fval = undefined;
    if (array_length(_args) > 2)
    {
        _fval = _args[2];
        if (is_real(real(_fval)) && string(real(_fval)) == string(_fval)) _fval = real(_fval);
    }
    // Validate once immediately, so locking a nonexistent thing doesn't look like it worked
    var _okf = 0;
    if (_fscope == "global") { if (variable_global_exists(_fvar)) _okf = 1; }
    else
    {
        var _foi = asset_get_index(_fscope);
        if (_foi >= 0) { var _finst = instance_find(_foi, 0); if (_finst != noone && variable_instance_exists(_finst, _fvar)) _okf = 1; }
    }
    if (_okf == 0)
    {
        ntl_console_log(ntl_t("out.fail") + ntl_ts("freeze.nf", [_fscope, _fvar]));
        return 1;
    }
    array_push(global.ntl_freeze, [_fscope, _fvar, _fval]);
    ntl_console_log((is_undefined(_fval)) ? ntl_ts("freeze.ok_cur", [_fscope, _fvar]) : ntl_ts("freeze.ok_val", [_fscope, _fvar, string(_fval)]));
    return 1;
}

// ---- autorun [file]: run the startup script ----
if (_cmd == "autorun") { ntl_console_autorun(_rest); return 1; }

return 0;
