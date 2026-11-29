/// ntl_autoskip() - top level: auto-skip the chapter selector per config and enter the target chapter directly

// ⚠ This used to require an official obj_CHAPTER_SELECT instance - but on takeover we **destroyed** it (and its whole hierarchy),
//   so auto-skip always returned early and the config did nothing (measured: auto_skip_selector=1 had no effect at all).
if (ntl_is_root() != 1) return 0;
if (global.ntl_ch_loaded != 1) return 0;
if (!variable_global_exists("ntl_cfg")) return 0;

if (global.ntl_autoskip_done == 1) return 0;
if (ds_map_find_value(global.ntl_cfg, "auto_skip_selector") != 1) return 0;

var _delay = ds_map_find_value(global.ntl_cfg, "auto_skip_delay");
if (global.ntl_autoskip_frame < _delay)
{
    global.ntl_autoskip_frame += 1;
    return 0;
}
global.ntl_autoskip_done = 1;

// Prefer specifying by id; otherwise use the chapter ordinal
var _id = ds_map_find_value(global.ntl_cfg, "auto_chapter_id");
if (string_length(_id) > 0 && global.ntl_ch_loaded == 1)
{
    var _n = array_length(global.ntl_ch);
    for (var _i = 0; _i < _n; _i += 1)
    {
        var _m = global.ntl_ch[_i];
        if (ds_map_find_value(_m, "id") == _id)
        {
            var _kind = ds_map_find_value(_m, "kind");
            var _order = real(ds_map_find_value(_m, "order"));
            if (_kind == "external")
            {
                ntl_log("auto", "auto-launching external chapter: " + _id);
                return ntl_ext_launch(_m);
            }
            if (_kind == "timeline")
            {
                var _dir = ds_map_find_value(_m, "dir");
                var _params2 = "";
                try { _params2 = get_chapter_switch_parameters(); } catch (e) { _params2 = " launcher"; }
                ntl_log("auto", "auto-entering timeline chapter: " + _id);
                // ★ Watchdog scene (2026-09-30): see api/ntl_chg_watch.gml
                global.ntl_chg_pending = 1;
                global.ntl_chg_frame = global.ntl_frames;
                global.ntl_chg_try = 0;
                global.ntl_chg_dir = _dir;
                global.ntl_chg_full = "/" + _dir;
                global.ntl_chg_kind = "timeline";
                global.ntl_chg_order = _order;
                global.ntl_chg_args = "-game data.win" + _params2;
                global.ntl_chg_wd = working_directory;
                global.ntl_chg_pd = program_directory;
                // ★ t35 F3 (t30 real machine §12: the ntl_chg*/working_directory/program_directory/
                //   parameter_string/ntl_is_root are not written on the normal path) - write them all at once when registering the scene, so a real-machine review needn't guess again.
                var _chgps = "";
                // ★ Verified on a real machine 2026-10-02: parameter_string() crashes the whole process with 0xc0000005 in this run time
      //   (four times in the same bucket in the Windows event log, Application Error id=1000), showing up as "the process disappears after pressing Z to enter a chapter".
      //   The call has been removed completely - do not add it back.
      _chgps = "<parameter_string unavailable>";
                var _chgmsg = "[chg] dir=" + _dir + " pfx=" + "/" + " full=" + "/" + _dir
                        + " kind=timeline order=" + string(_order) + " wd=" + working_directory + " pd=" + program_directory
                        + " parameter_string=" + _chgps + " args=" + ("-game data.win" + _params2) + " ntl_is_root=" + string(ntl_is_root())
                        + " frame=" + string(global.ntl_frames);
                ntl_log("auto", _chgmsg);
                game_change("/" + _dir, "-game data.win" + _params2);
                return 1;
            }
            ntl_log("auto", "auto-entering chapter " + string(_order) + " (id=" + _id + ")");
            return ntl_goto_chapter(_order);
        }
    }
    ntl_log("auto", "[Warning] chapter id not found: " + _id);
    return 0;
}

var _ch = ds_map_find_value(global.ntl_cfg, "auto_chapter");
if (_ch >= 1)
{
    ntl_log("auto", "auto-entering chapter " + string(_ch));
    return ntl_goto_chapter(_ch);
}
return 0;
