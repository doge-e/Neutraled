/// ntl_chg_watch() - game_change watchdog: retry in escalating steps when a chapter switch silently fails
// Background (user testing 2026-09-30): after returning to the hub from the in-chapter menu "back to chapter select", 30 consecutive
//   Enter presses failed to switch away - every log entry showed ntl_goto_chapter -> /chapterN_windows, but the process
//   never changed once. game_change returns nothing, and on failure it **throws no exception and reports no error**, so the caller always believes
//   it succeeded (that is the "silent failure").
// Approach: before game_change the caller records the scene (a series of ntl_chg_* globals with working_directory /
//   program_directory / target directory / arguments / ordinal / chapter type); this function is called every frame by events/Step_1.gml
//   (it runs in every process). Still running this process after >=90 frames = that game_change did not take effect,
//   so it retries in escalating steps, logging the run-time scene at each step; if every step fails it shows a visible notice and stops.
// Steps: (1) the official entry obj_CHAPTER_SELECT.launch_game(chapter number) (official chapters only; if the instance is deactivated, activate it first)
//       (2) alternate prefixes "/", "" (relative to the current directory) and "/../", one try each (the directory prefix of game_change varies per process)
//       (3) if none works: toast "chapter launch failed" + log, clear pending and stop retrying
// Double-launch protection: (1) globals are process-level - if the switch really happened, the new process has no ntl_chg_pending at all;
//   (2) every retry first compares working_directory / program_directory; if they changed, the context has already switched;
//   (3) each step is tried only once, one step per 90 frames (never two game_change calls in one frame); (4) the flag is cleared after failure.
if (!variable_global_exists("ntl_chg_pending")) return 0;
if (global.ntl_chg_pending != 1) return 0;

var _chgRetryFrames = 90;   // ~1.5 seconds; on a successful switch the process is long gone
if (!variable_global_exists("ntl_chg_frame")) global.ntl_chg_frame = global.ntl_frames;
if (!variable_global_exists("ntl_chg_try")) global.ntl_chg_try = 0;

// Frame-counter guard: if ntl_frames is ever reset (game restarted in the same process), only shift the timer later, never retry early
if (global.ntl_chg_frame > global.ntl_frames) global.ntl_chg_frame = global.ntl_frames;
if (global.ntl_frames - global.ntl_chg_frame < _chgRetryFrames) return 0;

// Still in the original process? (context changed => the switch actually took effect)
var _chgSame = 1;
if (variable_global_exists("ntl_chg_wd"))
{
    try { if (working_directory != global.ntl_chg_wd) _chgSame = 0; } catch (e_chgwd) { }
}
if (variable_global_exists("ntl_chg_pd"))
{
    try { if (program_directory != global.ntl_chg_pd) _chgSame = 0; } catch (e_chgpd) { }
}
if (_chgSame != 1)
{
    global.ntl_chg_pending = 0;
    ntl_log("auto", "[chg] watchdog withdrawn: working_directory / program_directory changed - the switch did take effect");
    return 0;
}

global.ntl_chg_try += 1;
global.ntl_chg_frame = global.ntl_frames;
var _chgTry = global.ntl_chg_try;
var _chgDir = "?";
if (variable_global_exists("ntl_chg_dir")) _chgDir = string(global.ntl_chg_dir);
var _chgArgs = "-game data.win";
if (variable_global_exists("ntl_chg_args")) _chgArgs = string(global.ntl_chg_args);
var _chgOrder = -1;
if (variable_global_exists("ntl_chg_order")) _chgOrder = global.ntl_chg_order;
var _chgKind = "official";
if (variable_global_exists("ntl_chg_kind")) _chgKind = string(global.ntl_chg_kind);

ntl_log("auto", "[chg] watchdog retry level " + string(_chgTry) + ": target=" + _chgDir + " args=" + _chgArgs
        + " ordinal=" + string(_chgOrder) + " kind=" + _chgKind
        + " working_directory=" + working_directory + " program_directory=" + program_directory
        + " parameter_string=disabled" + " ntl_is_root()=" + string(ntl_is_root())
        + " frame=" + string(global.ntl_frames));

if (_chgTry == 1)
{
    // (1) Official entry - but only for official chapters: the ordinal of a timeline/external entry is not the official chapter number,
    //     so calling launch_game with it switches to a different **official** chapter (worse), hence timelines skip straight to step (2).
    if (_chgKind != "official")
    {
        ntl_log("auto", "[chg] target is not an official chapter (kind=" + _chgKind + "), skipping the official-entry step");
    }
    else
    {
        var _chgSel = asset_get_index("obj_CHAPTER_SELECT");
        if (_chgSel < 0)
        {
            ntl_log("auto", "[chg] this build has no obj_CHAPTER_SELECT, skipping the official-entry step");
        }
        else
        {
            // The official selector was deactivated by us (instance_deactivate_object) - activate it before calling it
            try { if (instance_number(_chgSel) <= 0) instance_activate_object(_chgSel); } catch (e_chgact) { }
            var _chgInst = instance_find(_chgSel, 0);
            if (_chgInst == noone)
            {
                ntl_log("auto", "[chg] no usable official selector instance, skipping the official-entry step");
            }
            else
            {
                try
                {
                    _chgInst._target_chapter = _chgOrder;
                    _chgInst.launch_game(_chgOrder);
                    ntl_log("auto", "[chg] switched to the official entry launch_game(" + string(_chgOrder) + ")");
                }
                catch (e_chgl) { ntl_log("auto", "[chg] official entry call failed: " + string(e_chgl)); }
            }
        }
    }
}
else if (_chgTry <= 4)
{
    // (2) Alternate prefixes: stage 2 "/", stage 3 "" (relative to the current directory), stage 4 '/../'
    var _chgPfxs = ["/", "", "/../"];
    var _chgPf = _chgPfxs[_chgTry - 2];
    ntl_log("auto", "[chg] retrying with a different prefix game_change(" + string(_chgPf) + _chgDir + ", " + _chgArgs + ")");
    try { game_change(_chgPf + _chgDir, _chgArgs); } catch (e_chgg) { ntl_log("auto", "[chg] prefix retry threw: " + string(e_chgg)); }
}
else
{
    // (3) If every step fails: show a visible notice (chapter selector toast / panel hint), then stop.
    global.ntl_chg_pending = 0;
    global.ntl_root_toast = ntl_t("root.launch_fail");
    global.ntl_root_toast_frames = 300;
    ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=root.launch_fail text=" + string(global.ntl_root_toast));
    if (variable_global_exists("ntl_modmenu_msg"))
    {
        global.ntl_modmenu_msg = ntl_t("root.launch_fail");
        global.ntl_modmenu_msg_frames = 300;
        ntl_log("modmenu", "[Panel hint] lang=" + string(global.ntl_lang) + " key=root.launch_fail text=" + string(global.ntl_modmenu_msg));
    }
    ntl_log("auto", "[chg] chapter launch failed: the official entry and all three prefixes were tried; target " + _chgDir + " still did not take effect (stopped here)");
}

return 1;
