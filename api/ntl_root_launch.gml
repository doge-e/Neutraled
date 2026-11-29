/// ntl_root_launch(slot) -- launch the chapter for the given slot on the current page
var _k = argument[0];
var _items = ntl_root_page_items(global.ntl_ch_page);
if (_k < 0 || _k >= 7) return 0;
var _idx = _items[_k];
if (_idx < 0) return 0;
var _m = global.ntl_ch[_idx];
if (ds_map_find_value(_m, "enabled") != 1)
{
    // Fix 2026-09-29: this used to only write a log line, with no on-screen reaction (players thought the key was broken).
    //   Reuses the chapter selector's own brief hint (drawing: ntl_root_draw.gml:113-120).
    // ★ Fix for the user-reported issue (2026-10-03): the confirm key itself **no longer makes a sound** (see the confirm block in api/ntl_root_step.gml)
    //   -- so "did not actually launch" must be voiced here, otherwise the player presses the key with no feedback at all.
    ntl_ui_sfx("confirm");
    global.ntl_root_toast = ntl_t("menu.ch_none");
    global.ntl_root_toast_frames = 90;
    ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=menu.ch_none text=" + string(global.ntl_root_toast));
    ntl_log("root", "This chapter has no content (not enabled)");
    return 0;
}

var _kind = ds_map_find_value(_m, "kind");
var _order = real(ds_map_find_value(_m, "order"));
var _dir = ds_map_find_value(_m, "dir");

// ---- External-engine chapters (projects such as Kristal that ship their own run time) ----
// Why this way: Kristal is a LÖVE project (main.lua + conf.lua + data/) with no GameMaker data.win,
// so it simply cannot be loaded in this run time. Rather than port the engine, "exit the game -> bring up its own engine to run that project":
// plugin loading, save progress and clear judging all stay native Kristal behavior.
if (_kind == "external")
{
    // ★ Key point: the official chapter selector **itself** is also listening for Enter. External entries have an empty dir,
    //   and the official logic feeds it to game_change("") -> ending the game outright (this is the real culprit behind "persistent code never runs").
    //   So after we handle it, the confirm key state is wiped clean so that official frame sees nothing.
    var _rc = ntl_ext_launch(_m);
    try { keyboard_clear(vk_enter); } catch (e) { }
    try { keyboard_clear(vk_space); } catch (e) { }
    try { keyboard_clear(ord("Z")); } catch (e) { }
    try { keyboard_clear(ord("X")); } catch (e) { }
    return _rc;
}

if (_kind == "timeline")
{
    // get_chapter_switch_parameters() must be passed: its "launcher" parameter decides
    // global.launcher -> the audio path becomes working_directory + "../mus/" (omitting it makes asset loading fail)
    ntl_log("root", "Starting parallel timeline: " + string(ds_map_find_value(_m, "id")) + " -> /" + _dir);
    var _params = "";
    try { _params = get_chapter_switch_parameters(); } catch (e) { _params = " launcher"; }
    // ★ Watchdog on-device state (2026-09-30): see api/ntl_chg_watch.gml
    global.ntl_chg_pending = 1;
    global.ntl_chg_frame = global.ntl_frames;
    global.ntl_chg_try = 0;
    global.ntl_chg_dir = _dir;
    global.ntl_chg_full = "/" + _dir;
    global.ntl_chg_kind = "timeline";
    global.ntl_chg_order = _order;
    global.ntl_chg_args = "-game data.win" + _params;
    global.ntl_chg_wd = working_directory;
    global.ntl_chg_pd = program_directory;
    // ★ t35 F3 (t30 on real hardware section 12: the contract requires ntl_chg*/working_directory/program_directory/
    //   parameter_string/ntl_is_root to be on disk on the normal path) -- register everything at once when recording the state, so an on-device review need not guess again.
    var _chgps = "";
    // ★ 2026-10-02 on-device proof: parameter_string() crashes the whole process with 0xc0000005 in this run time; the call was removed, do not add it back.
    _chgps = "<parameter_string unavailable>";
    var _chgmsg = "[chg] dir=" + _dir + " pfx=" + "/" + " full=" + "/" + _dir
            + " kind=timeline order=" + string(_order) + " wd=" + working_directory + " pd=" + program_directory
            + " parameter_string=" + _chgps + " args=" + ("-game data.win" + _params) + " ntl_is_root=" + string(ntl_is_root())
            + " frame=" + string(global.ntl_frames);
    ntl_log("root", _chgmsg);
    game_change("/" + _dir, "-game data.win" + _params);
    return 1;
}

ntl_log("root", "Starting chapter " + string(_order) + " (" + _kind + ")");
return ntl_goto_chapter(_order);
