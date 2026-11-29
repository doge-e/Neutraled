/// ntl_goto_chapter(chapter) - switch chapters directly
/// [MOVED] The official selector's launch_game is internally just game_change(dir, "-game data.win" + params),
/// so here we use **our own chapter table** (chapters.json → global.ntl_ch) to get dir and no longer depend on obj_CHAPTER_SELECT.
/// That lets Neutraled control chapter selection completely (the official object no longer listens for Enter, so external chapters can stay resident and switch back instantly).
/// Returns 1 on success / 0 on failure (falls back to the official object when the table has no entry).
var _ch = argument[0];
var _dir = "";
if (global.ntl_ch_loaded == 1)
{
    var _n = array_length(global.ntl_ch);
    for (var _i = 0; _i < _n; _i += 1)
    {
        var _m = global.ntl_ch[_i];
        if (real(ds_map_find_value(_m, "order")) != _ch) continue;
        if (ds_map_find_value(_m, "kind") != "official") continue;
        var _d = ds_map_find_value(_m, "dir");
        if (is_string(_d) && string_length(_d) > 0) { _dir = _d; break; }
    }
}
if (_dir != "")
{
    var _params = "";
    try { _params = get_chapter_switch_parameters(); } catch (e) { _params = " launcher"; }
    // ★ game_change resolves its directory relative to the **current** game directory (measured over the full flow on 2026-09-28):
    //   in a root process "/chapterdir" is enough; but in a chapter process (working_directory = chapterN_windows)
    //   you must use "/../chapterdir" to get back to the game root first and then into a sibling directory, otherwise game_change silently does nothing
    //   - symptom: goto 3 inside a chapter only printed "jumping to chapter 3..." while the game did not move at all (though the log did record game_change).
    //   the official scr_chapterswitch on Windows uses exactly "/../chapter" + N + "_windows".
    var _pfx = (ntl_is_root() == 1) ? "/" : "/../";
    ntl_log("auto", "ntl_goto_chapter -> " + _pfx + _dir + " (migration implementation: direct game_change)");
    // ★ Watchdog scene (2026-09-30): when game_change fails it **neither reports an error nor returns** (user testing: the log has
    //   the call, yet the process does not budge), so we first record the scene, and ntl_chg_watch() (api/ntl_chg_watch.gml)
    //   retries in escalating steps after >=90 frames: official entry → change prefix → visible notice.
    global.ntl_chg_pending = 1;
    global.ntl_chg_frame = global.ntl_frames;
    global.ntl_chg_try = 0;
    global.ntl_chg_dir = _dir;
    global.ntl_chg_full = _pfx + _dir;
    global.ntl_chg_kind = "official";
    global.ntl_chg_order = _ch;
    global.ntl_chg_args = "-game data.win" + _params;
    global.ntl_chg_wd = working_directory;
    global.ntl_chg_pd = program_directory;
    // ★ t35 F3 (t30 real machine §12: the ntl_chg*/working_directory/program_directory/
    //   parameter_string/ntl_is_root are not written on the normal path) - write them all at once when registering the scene, so a real-machine review needn't guess again.
    var _chgps = "";
    // ★ Verified on a real machine 2026-10-02: parameter_string() crashes the whole process with 0xc0000005 in this run time, so the call was removed - do not add it back.
    _chgps = "<parameter_string unavailable>";
    var _chgmsg = "[chg] dir=" + _dir + " pfx=" + _pfx + " full=" + _pfx + _dir
            + " kind=official order=" + string(_ch) + " wd=" + working_directory + " pd=" + program_directory
            + " parameter_string=" + _chgps + " args=" + ("-game data.win" + _params) + " ntl_is_root=" + string(ntl_is_root())
            + " frame=" + string(global.ntl_frames);
    ntl_log("auto", _chgmsg);
    game_change(_pfx + _dir, "-game data.win" + _params);
    return 1;
}
// ---- Fallback: still go through the official object (the official instance is now **deactivated** by us - activate it before scanning) ----
try { instance_activate_object(asset_get_index("obj_CHAPTER_SELECT")); } catch (e_act) { }
var _inst = noone;
var _count = instance_count;
for (var _i = 0; _i < _count; _i += 1)
{
    var _o = instance_id[_i];
    if (_o == noone) continue;
    if (object_get_name(_o.object_index) == "obj_CHAPTER_SELECT")
    {
        _inst = _o;
        break;
    }
}
if (_inst == noone)
{
    ntl_log("auto", "ntl_goto_chapter: obj_CHAPTER_SELECT instance not found");
    return 0;
}
_inst._target_chapter = _ch;
ntl_log("auto", "ntl_goto_chapter -> chapter " + string(_ch));
_inst.launch_game(0);
return 1;
