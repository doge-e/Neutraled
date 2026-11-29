/// ntl_modmenu_goto(idx) - panel chapter view: enter the chapter corresponding to global.ntl_ch[idx]
if (!variable_global_exists("ntl_ch_loaded") || global.ntl_ch_loaded != 1)
{
    global.ntl_modmenu_msg = ntl_t("menu.ch_none");
    global.ntl_modmenu_msg_frames = 90;
    ntl_log("modmenu", "[Panel hint] lang=" + string(global.ntl_lang) + " key=menu.ch_none text=" + string(global.ntl_modmenu_msg));
    return 0;
}
var _n = array_length(global.ntl_ch);
if (argument[0] < 0 || argument[0] >= _n) return 0;
var _m = global.ntl_ch[argument[0]];
if (ds_map_find_value(_m, "enabled") != 1)
{
    global.ntl_modmenu_msg = ntl_t("menu.ch_none");
    global.ntl_modmenu_msg_frames = 90;
    ntl_log("modmenu", "[Panel hint] lang=" + string(global.ntl_lang) + " key=menu.ch_none text=" + string(global.ntl_modmenu_msg));
    return 0;
}
var _order = real(ds_map_find_value(_m, "order"));
var _kind = string(ds_map_find_value(_m, "kind"));
ntl_log("modmenu", "[Panel] Entering chapter " + string(_order) + " (kind=" + _kind + ")");
ntl_modmenu_close();
if (_kind == "external") return ntl_ext_launch(_m);
// Fix 2026-09-29: timeline entries used to fall straight into ntl_goto_chapter(order), which only recognizes kind==official,
//   so "clicking a parallel timeline in the panel" opened the official chapter with the same Order (clicking StoryNarrators Test went into chapter 1).
//   A timeline has its own deploy directory dir, so we must game_change to it the same way the chapter selector does.
if (_kind == "timeline")
{
    var _dir = string(ds_map_find_value(_m, "dir"));
    if (string_length(_dir) <= 0)
    {
        global.ntl_modmenu_msg = ntl_t("menu.ch_none");
        global.ntl_modmenu_msg_frames = 90;
        ntl_log("modmenu", "[Panel hint] lang=" + string(global.ntl_lang) + " key=menu.ch_none text=" + string(global.ntl_modmenu_msg));
        return 0;
    }
    var _params = "";
    try { _params = get_chapter_switch_parameters(); } catch (e) { _params = " launcher"; }
    // game_change resolves its directory against the current game directory: a root process uses /, a chapter process must go back to the game root first (see ntl_goto_chapter.gml:24-29)
    var _pfx = (ntl_is_root() == 1) ? "/" : "/../";
    ntl_log("modmenu", "[Panel] Starting parallel timeline " + string(ds_map_find_value(_m, "id")) + " -> " + _pfx + _dir);
    // ★ Watchdog scene (2026-09-30): see api/ntl_chg_watch.gml
    global.ntl_chg_pending = 1;
    global.ntl_chg_frame = global.ntl_frames;
    global.ntl_chg_try = 0;
    global.ntl_chg_dir = _dir;
    global.ntl_chg_full = _pfx + _dir;
    global.ntl_chg_kind = "timeline";
    global.ntl_chg_order = _order;
    global.ntl_chg_args = "-game data.win" + _params;
    global.ntl_chg_wd = working_directory;
    global.ntl_chg_pd = program_directory;
    // ★ t35 F3 (t30 real machine §12: the ntl_chg*/working_directory/program_directory/
    //   parameter_string/ntl_is_root are not written on the normal path) - write them all at once when registering the scene, so a real-machine review needn't guess again.
    var _chgps = "";
    // ★ Verified on a real machine 2026-10-02: parameter_string() crashes the whole process with 0xc0000005 in this run time; the call was removed - do not add it back.
    _chgps = "<parameter_string unavailable>";
    var _chgmsg = "[chg] dir=" + _dir + " pfx=" + _pfx + " full=" + _pfx + _dir
            + " kind=timeline order=" + string(_order) + " wd=" + working_directory + " pd=" + program_directory
            + " parameter_string=" + _chgps + " args=" + ("-game data.win" + _params) + " ntl_is_root=" + string(ntl_is_root())
            + " frame=" + string(global.ntl_frames);
    ntl_log("modmenu", _chgmsg);
    game_change(_pfx + _dir, "-game data.win" + _params);
    return 1;
}
return ntl_goto_chapter(_order);
