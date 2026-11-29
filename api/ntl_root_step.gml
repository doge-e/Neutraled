/// ntl_root_step() —— input handling for the top-level chapter screen (only active when the official selector exists)
// ---- Idle wait for external engine chapters (Kristal) --------------------------------------
// ★★★ 2026-09-30 rewrite (user-reported incident): the old version, after writing the request, parked **immediately** —— muted audio + changed the window title
//   to "external chapter running" + swallowed all input, for up to 45 minutes. When the user launched via Steam alone there was no
//   --watch-external watcher process at all, so the launch request was never consumed ⇒ the user could only kill the process. It is now split into three stages:
//   ① confirmation gate (≤120 frames ≈ 2 seconds): the request file is consumed (the watcher deletes it on read, see builder/Program.cs:1068)
//      or Neutraled/external-running.txt appears (written when the watcher starts the external engine, Program.cs:1120)
//      ⇒ only then is "someone really is out there" true; during confirmation we **do not mute, do not change the title**, but selector input is frozen as of this fix.
//   ② cannot confirm ⇒ never park: clear the flags, restore volume and title, delete the unwanted request file, show a visible hint
//      (ext.no_watcher), and input stays usable as usual.
//   ③ even after parking there is an escape hatch: pressing Esc returns to the game immediately; when external-running.txt never appeared we wait only
//      600 frames (≈10 seconds), and only use the 45-minute fallback when it did appear.
//
// ★★★ User-reported fix (2026-10-03): "after choosing a chapter you should not be able to operate the selector again until you return"
//   pressing Enter/Z to pick a chapter **locks it immediately** (see the confirm branch at the end of the file): navigation / paging / search / language /
//   confirm are all frozen until ① we return to the selector (park exits normally / the external engine exits) ② this launch is cancelled
//   (no watcher process :86-95, run-time directory still not writable after 15 seconds :38-46).
//   A self-heal runs here: neither "launching" nor "waiting in the background" ⇒ the lock must be open,
//   so no abnormal path can permanently lock the selector.
if (!variable_global_exists("ntl_launch_locked")) global.ntl_launch_locked = 0;
if (!variable_global_exists("ntl_launch_locked_n")) global.ntl_launch_locked_n = 0;
var _launchBusy = ((variable_global_exists("ntl_ext_launching") && global.ntl_ext_launching == 1)
    || (variable_global_exists("ntl_ext_running") && global.ntl_ext_running == 1));
if (!_launchBusy && global.ntl_launch_locked == 1)
{
    global.ntl_launch_locked = 0;
    global.ntl_launch_locked_n = 0;
    ntl_log("root", "[root] Selector input unfrozen (no launch / wait in progress)");
}
var _extParked = (variable_global_exists("ntl_ext_running") && global.ntl_ext_running == 1);
if (variable_global_exists("ntl_ext_launching") && global.ntl_ext_launching == 1)
{
    // Probe: confirm the background branch is really executed (used to debug "changed it but no effect")
    if (!variable_global_exists("ntl_ext_probe")) { global.ntl_ext_probe = 1; ntl_log("ext", "[ext] probe: background branch took over, frames left " + string(global.ntl_ext_wait)); }
    if (!variable_global_exists("ntl_ext_wait")) global.ntl_ext_wait = 20;
    global.ntl_ext_wait -= 1;
    // ★ Only run when "not yet switched over": this used to check only <= 0, so once it hit zero it was true **every frame** →
    //   the log got flooded (measured 94 lines in 3 seconds) + ntl_ext_frames was cleared every frame (the timeout fallback was permanently dead).
    if (!_extParked && global.ntl_ext_wait <= 0)
    {
        if (!variable_global_exists("ntl_ext_confirmed")) global.ntl_ext_confirmed = 0;
        if (!variable_global_exists("ntl_ext_req_frame")) global.ntl_ext_req_frame = global.ntl_frames;
        if (!variable_global_exists("ntl_ext_park_seen")) global.ntl_ext_park_seen = 0;
        if (!variable_global_exists("ntl_ext_req_seen")) global.ntl_ext_req_seen = 0;
        // ★ User-reported fix (2026-10-03 "entering a kristal chapter with no save should not prompt, it should auto-repair and continue"):
        //   when the run-time directory is not writable, ntl_ext_launch **suspends** the launch request instead of showing a prompt (see api/ntl_rt_stash.gml).
        //   Here, on every pass through the gate (about 20 frames), we repair the directory again and retry the write; on success we rejoin the normal confirmation flow below.
        //   ⚠ while suspended the confirmation stage must be skipped, otherwise after 120 frames "the request was not written out yet" is misjudged as "nobody consumed it" → false toast.
        if (variable_global_exists("ntl_rt_pending_txt") && string_length(string(global.ntl_rt_pending_txt)) > 0)
        {
            var _rtRc = ntl_rt_retry();
            global.ntl_ext_wait = 20;
            if (_rtRc == 2)
            {
                // Fallback: only after ≈15 seconds of still being broken (even the automatic link-target creation failed) show a visible hint once and release input
                ntl_rt_stash_clear();
                global.ntl_ext_launching = 0;
                global.ntl_ext_wait = 0;
                global.ntl_root_toast = ntl_t("ext.no_runtime");
                global.ntl_root_toast_frames = 600;
                ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=ext.no_runtime text=" + string(global.ntl_root_toast));
                ntl_log("ext", "[Error] Run time directory still not writable within 15 seconds (auto repair failed), abandoning this launch");
            }
        }
        else if (global.ntl_ext_confirmed != 1)
        {
            var _extReq = ntl_rt_path("launch-request.json");
            var _extSeen = 0;
            // ★ F-3 (t25 review): **must not** treat "the request file does not exist" as "already consumed by the watcher" —
            //   if the request never hit disk, was wiped by a third party, or was written to a different working directory, the old code would immediately misjudge it as confirmed
            //   and park; the boundary was up to 600 frames (≈10 seconds) of muted audio + a false toast.
            //   Now we only accept **actually observed signs of consumption**: the request file "was seen to exist first and only then ceased to exist"
            //   (ntl_ext_launch.gml sets ntl_ext_req_seen = 1 when the write and read-back succeed),
            //   or external-running.txt written by the watcher appears. Neither ⇒ treat as unconfirmed.
            var _extReqNow = 0;
            try { if (file_exists(_extReq)) _extReqNow = 1; } catch (e_extr1) { _extReqNow = 0; }
            if (_extReqNow == 1)
            {
                global.ntl_ext_req_seen = 1;
            }
            else if (global.ntl_ext_req_seen == 1)
            {
                _extSeen = 1;
                ntl_log("ext", "[ext] Launch request consumed by the watcher (file went from existing to missing)");
            }
            try { if (file_exists(ntl_rt_path("external-running.txt"))) _extSeen = 1; } catch (e_extr2) { }
            if (_extSeen == 1)
            {
                global.ntl_ext_confirmed = 1;
                ntl_log("ext", "[ext] Watcher confirmed to have taken over (request consumed / external engine started), entering background wait");
            }
            else
            {
                var _extWaited = global.ntl_frames - global.ntl_ext_req_frame;
                if (_extWaited < 0) _extWaited = 0;
                if (_extWaited <= 120)
                {
                    // Inside the confirmation window: no muting, no title change (selector input has been frozen since that fix —— after the user picks a chapter
                    // they should no longer be able to operate the selector; we do not unfreeze here, we wait for park to exit or for the cancel branch above to release it uniformly)
                    global.ntl_ext_wait = 0;
                }
                else
                {
                    global.ntl_ext_launching = 0;
                    global.ntl_ext_wait = 0;
                    try { audio_master_gain(1); } catch (e_extg1) { }
                    try { window_set_caption("DELTARUNE"); } catch (e_extc1) { }
                    try { if (file_exists(_extReq)) file_delete(_extReq); } catch (e_extd1) { }
                    global.ntl_root_toast = ntl_t("ext.no_watcher");
                    global.ntl_root_toast_frames = 300;
                    ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=ext.no_watcher text=" + string(global.ntl_root_toast));
                    ntl_log("ext", "[ext] No watcher detected (launch request consumed by nobody for " + string(_extWaited) + " frames): background wait cancelled, input left usable");
                }
            }
        }
        if (variable_global_exists("ntl_ext_confirmed") && global.ntl_ext_confirmed == 1)
        {
            global.ntl_ext_running = 1;
            global.ntl_ext_frames = 0;
            global.ntl_ext_park_wd = working_directory;
            // ★ User-reported fix (2026-10-03 "after entering an external chapter the chapter selector is not muted"):
            //   this is only the first mute; the real mute is re-asserted every frame in the park idle branch below
            //   (audio_master_gain gets overridden by the game's own volume logic, and failures used to be swallowed by an empty catch).
            try { audio_master_gain(0); } catch (e_exta1) { ntl_log("ext", "[ext] audio_master_gain(0) failed when entering background wait: " + string(e_exta1)); }
            try { window_set_caption(ntl_t("root.caption")); } catch (e_extk1) { }
            ntl_log("ext", "[ext] Entering background wait: returns here automatically after the external chapter exits (process no longer restarted)");
            // ---- ★ User-reported fix (2026-10-03): one more safety net when park begins ----
            //   external-running.txt for this engine session has not appeared yet (ntl_ext_park_seen != 1) ⇒
            //   any return marker present at this moment can only be a leftover (see the cleanup in ntl_ext_launch.gml), so delete it.
            if (global.ntl_ext_park_seen != 1)
            {
                try
                {
                    if (file_exists(ntl_rt_path("external-exited.txt")))
                    {
                        file_delete(ntl_rt_path("external-exited.txt"));
                        ntl_log("ext", "[ext] Cleared a stale return marker before park begins (otherwise the external chapter would be misdetected as exited right away)");
                    }
                }
                catch (e_extclr) { ntl_log("ext", "[ext] Failed to clear the return marker before park: " + string(e_extclr)); }
            }
            _extParked = 1;
        }
    }
}
if (_extParked)
{
    if (!variable_global_exists("ntl_ext_frames")) global.ntl_ext_frames = 0;
    if (!variable_global_exists("ntl_ext_park_seen")) global.ntl_ext_park_seen = 0;
    global.ntl_ext_frames += 1;
    // ---- ★ User-reported fix (2026-10-03): **every frame** during park forces the mute ----
    //   Symptom: after entering an external chapter the chapter selector's BGM (AUDIO_STORY) was still playing.
    //   Cause: ① audio was muted only once when switching into park, and the game's own volume logic overrides audio_master_gain back;
    //         ② the original catch was empty ⇒ mute failures left no trace at all in dr-api.log, so they could not be diagnosed.
    //   Now: audio_master_gain(0) is re-asserted every frame, plus audio_pause_all() (pausing is independent of gain and is the most reliable);
    //   only when pause is unavailable does it fall back to audio_stop_all(), and on exit the exact path taken is undone.
    if (!variable_global_exists("ntl_ext_mute_tried"))
    {
        global.ntl_ext_mute_tried = 0;
        global.ntl_ext_paused = 0;
        global.ntl_ext_stopped = 0;
        global.ntl_ext_mute_warn = 0;
    }
    try { audio_master_gain(0); } catch (e_extg0)
    {
        if (global.ntl_ext_mute_warn != 1) { global.ntl_ext_mute_warn = 1; ntl_log("ext", "[ext] audio_master_gain(0) unavailable: " + string(e_extg0)); }
    }
    if (global.ntl_ext_stopped != 1)
    {
        try
        {
            audio_pause_all();
            if (global.ntl_ext_mute_tried != 1)
            {
                global.ntl_ext_mute_tried = 1;
                global.ntl_ext_paused = 1;
                ntl_log("ext", "[ext] All audio paused during park (muted while the external chapter runs)");
            }
        }
        catch (e_extp1)
        {
            if (global.ntl_ext_mute_warn != 2) { global.ntl_ext_mute_warn = 2; ntl_log("ext", "[ext] audio_pause_all unavailable, falling back to audio_stop_all: " + string(e_extp1)); }
            try { audio_stop_all(); global.ntl_ext_stopped = 1; } catch (e_extp2)
            {
                if (global.ntl_ext_mute_warn != 3) { global.ntl_ext_mute_warn = 3; ntl_log("ext", "[ext] audio_stop_all unavailable too, relying on audio_master_gain(0) only: " + string(e_extp2)); }
            }
        }
    }
    var _extMarker = ntl_rt_path("external-exited.txt");
    var _extDone = 0;
    try { if (file_exists(_extMarker)) _extDone = 1; } catch (e_extm1) { _extDone = 0; }
    var _extEsc = 0;
    try { _extEsc = ntl_key_fire(27, 0, 0); } catch (e_exte1) { _extEsc = 0; }
    var _extRunMark = 0;
    try { if (file_exists(ntl_rt_path("external-running.txt"))) _extRunMark = 1; } catch (e_extm2) { }
    if (_extRunMark == 1) global.ntl_ext_park_seen = 1;
    var _extTimeout = 0;
    if (global.ntl_ext_park_seen != 1)
    {
        // The external engine never started at all: wait only ≈10 seconds, do not sit through 45 minutes
        if (global.ntl_ext_frames > 600) _extTimeout = 1;
    }
    else
    {
        if (global.ntl_ext_frames > 162000) _extTimeout = 1;
    }
    if (_extDone == 1 || _extTimeout == 1 || _extEsc == 1)
    {
        global.ntl_ext_launching = 0;
        global.ntl_ext_running = 0;
        global.ntl_ext_wait = 0;
        global.ntl_ext_confirmed = 0;
        try { if (file_exists(_extMarker)) file_delete(_extMarker); } catch (e_extm3) { }
        // ★ User-reported fix: undo the park mute **in place** (pause → resume; BGM that was stopped → restart per the official behavior),
        //   always log failures instead of swallowing them with an empty catch.
        if (variable_global_exists("ntl_ext_paused") && global.ntl_ext_paused == 1)
        {
            try { audio_resume_all(); } catch (e_extr3) { ntl_log("ext", "[ext] audio_resume_all failed: " + string(e_extr3)); }
            global.ntl_ext_paused = 0;
        }
        else if (variable_global_exists("ntl_ext_stopped") && global.ntl_ext_stopped == 1)
        {
            global.ntl_ext_stopped = 0;
            var _extStream = -1;
            try { _extStream = audio_create_stream("mus/AUDIO_STORY.ogg"); } catch (e_exts1) { _extStream = -1; }
            if (_extStream < 0) { try { _extStream = audio_create_stream(working_directory + "../mus/AUDIO_STORY.ogg"); } catch (e_exts2) { _extStream = -1; } }
            if (_extStream >= 0)
            {
                var _extInst = -1;
                try { _extInst = audio_play_sound(_extStream, 90, 1); } catch (e_exts3) { _extInst = -1; }
                if (_extInst >= 0)
                {
                    try { audio_sound_gain(_extInst, 0.95, 0); } catch (e_exts4) { }
                    if (variable_global_exists("currentsong")) { global.currentsong[0] = _extStream; global.currentsong[1] = _extInst; }
                    ntl_log("ext", "[ext] Chapter selector BGM restarted (AUDIO_STORY.ogg)");
                }
                else ntl_log("ext", "[ext][Warning] BGM restart failed after returning to the chapter selector (audio_play_sound failed)");
            }
            else ntl_log("ext", "[ext][Warning] BGM restart failed after returning to the chapter selector (cannot open mus/AUDIO_STORY.ogg)");
        }
        if (variable_global_exists("ntl_ext_mute_tried")) global.ntl_ext_mute_tried = 0;
        // ★ User-reported fix (2026-10-03): on the way back, clear the stale key edges (GM pauses while the window is hidden,
        //   so a key pressed before hiding stays readable until the window is restored ⇒ it would falsely trigger a chapter launch / a false scroll).
        ntl_key_reset();
        try { audio_master_gain(1); } catch (e_exta2) { ntl_log("ext", "[ext] audio_master_gain(1) failed: " + string(e_exta2)); }
        try { window_set_caption("DELTARUNE"); } catch (e_extk2) { }
        if (_extEsc == 1)
        {
            // ★ F-2 (t25/t32 review): Esc must clear the key, otherwise the official object's Step still sees this press in the same frame
            //   (key reads go through ntl_key_fire, see api/ntl_key_fire.gml:1-5; the clear pattern matches this file :289 search exit, :420 quit confirm)
            keyboard_clear(vk_escape);
            global.ntl_root_toast = ntl_t("ext.park_timeout");
            ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=ext.park_timeout text=" + string(global.ntl_root_toast));
            global.ntl_root_toast_frames = 240;
            ntl_log("ext", "[ext] User pressed Esc to leave the background wait -- back in the game");
        }
        else if (_extTimeout == 1)
        {
            global.ntl_root_toast = ntl_t("ext.park_timeout");
            ntl_log("root", "[toast] lang=" + string(global.ntl_lang) + " key=ext.park_timeout text=" + string(global.ntl_root_toast));
            global.ntl_root_toast_frames = 240;
            ntl_log("ext", "[ext] Background wait timed out (external engine never appeared): back in the game");
        }
        else
        {
            ntl_log("ext", "[ext] External chapter exited -- back in the game (0-second return)");
        }
    }
    return 0;
}


// ★ User-reported fix (2026-10-03) wrap-up: when leaving the chapter selector, restore the background music gain we pushed down to 0.
//   Only that one music instance is affected; the select sound effect was never touched by us, so no restore action is needed.
if (variable_global_exists("ntl_sel_bgm_muted") && global.ntl_sel_bgm_muted == 1)
{
    var _sel_left = (asset_get_index("obj_CHAPTER_SELECT") < 0 || global.ntl_ch_loaded != 1);
    if (_sel_left)
    {
        var _sel_bgm_restore = 1;   // The official start_bgm's initial gain is 1
        if (variable_global_exists("ntl_sel_bgm_gain")) _sel_bgm_restore = global.ntl_sel_bgm_gain;
        try
        {
            if (variable_global_exists("ntl_sel_bgm_i") && global.ntl_sel_bgm_i >= 0)
            {
                audio_sound_gain(global.ntl_sel_bgm_i, _sel_bgm_restore, 0);
            }
        }
        catch (e_selbgm9) { }
        global.ntl_sel_bgm_muted = 0;
        global.ntl_sel_bgm_i = -1;
        ntl_log("root", "[root] Left the chapter selector: background music gain restored to " + string(_sel_bgm_restore));
    }
}

var _sel_obj = asset_get_index("obj_CHAPTER_SELECT");
if (_sel_obj < 0) return 0;
// The official object is already deactivated by us (non-destructive takeover) → do not depend on its instances; only check whether the chapter table is loaded
if (global.ntl_ch_loaded != 1) return 0;
// ★★★ User-reported fix (2026-10-03): inside the chapter selector **everything except the "select sound effect" is muted**
//   The user's words: "I think you could mute all sounds in the chapter selector except the select sound effect".
//   The official root launcher's music usage (measured by decompiling with ntl-builder --dump gml_Object_obj_CHAPTER_SELECT_Create_0):
//       start_bgm = function() { if (global.bgm == -4 || !audio_is_playing(global.bgm)) global.bgm = audio_play_sound(8, 15, 1); };
//       stop_bgm  = function() { if (global.bgm != -4) { audio_stop_sound(global.bgm); global.bgm = -4; } };
//       inside show_transition(): audio_sound_gain(global.bgm, 0, 500); audio_play_sound(sound_file, 50, 0, volume);  ← this one is the select sound effect
//   ⇒ the chapter selector's background music instance is exactly **global.bgm** (sound resource 8, looping, initial gain 1);
//     while the "select sound effect" is a separate one-shot instance created by show_transition() (sound_file), **not sharing global.bgm**,
//     so pushing down only global.bgm's gain achieves "keep only the select sound effect" —— exactly what the user wanted.
//   Never touch audio_master_gain(0) / audio_pause_all(): that would kill the select sound effect as well.
//   Re-asserted every frame: room changes / the settings menu / the official re-running start_bgm all override the gain back.
//   (2026-10-03 correction: earlier versions read global.currentsong[1], which is the **in-chapter** music handle and does not exist in root ⇒ the mute never took effect.)
if (!variable_global_exists("ntl_sel_bgm_muted")) global.ntl_sel_bgm_muted = 0;
if (!variable_global_exists("ntl_sel_bgm_warn")) global.ntl_sel_bgm_warn = 0;
if (!variable_global_exists("ntl_sel_bgm_i")) global.ntl_sel_bgm_i = -1;
if (variable_global_exists("bgm"))
{
    var _sel_bgm = -4;   // The official code uses -4 to mean "no background music"
    try { _sel_bgm = global.bgm; } catch (e_selbgm0) { _sel_bgm = -4; }
    var _sel_play = 0;
    if (_sel_bgm != -4)
    {
        try { _sel_play = audio_is_playing(_sel_bgm); } catch (e_selbgm1) { _sel_play = 0; }
    }
    if (_sel_play == 1)
    {
        try
        {
            if (global.ntl_sel_bgm_muted != 1)
            {
                var _sel_g0 = 1;   // audio_play_sound(8, 15, 1)'s initial gain is 1
                try { _sel_g0 = audio_sound_get_gain(_sel_bgm); } catch (e_selbgm3) { _sel_g0 = 1; }
                if (_sel_g0 <= 0) _sel_g0 = 1;   // Do not mistake a leftover 0 from last time for the "original gain"
                global.ntl_sel_bgm_gain = _sel_g0;
                global.ntl_sel_bgm_muted = 1;
                ntl_log("root", "[root] Chapter selector: background music muted (global.bgm=" + string(_sel_bgm) + ", original gain " + string(_sel_g0) + "), selection sfx kept");
            }
            global.ntl_sel_bgm_i = _sel_bgm;
            audio_sound_gain(_sel_bgm, 0, 0);
        }
        catch (e_selbgm2)
        {
            if (global.ntl_sel_bgm_warn != 1)
            {
                global.ntl_sel_bgm_warn = 1;
                ntl_log("root", "[root] Chapter selector mute failed (audio_sound_gain): " + string(e_selbgm2));
            }
        }
    }
    else
    {
        // The music is not playing right now (e.g. show_transition already faded it out / stop_bgm) → clear the mute state and push again when start_bgm runs
        global.ntl_sel_bgm_muted = 0;
        global.ntl_sel_bgm_i = -1;
    }
}

// ★★★ While the console is open the chapter selector does not respond to any input at all (including Enter/Z to enter a chapter)
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return 0;

// Disable input on the official chapter UI (the visuals are covered by us and the input is handled by us)
var _ui_obj = asset_get_index("obj_ui_chapter");
if (_ui_obj >= 0)
{
    var _cnt = instance_number(_ui_obj);
    for (var _i = 0; _i < _cnt; _i += 1)
    {
        var _ui = instance_find(_ui_obj, _i);
        if (_ui != noone)
        {
            try { _ui._input_enabled = false; } catch (e) { ntl_log("root", "[ntl] ntl_root_step.gml:20 failed to disable _input_enabled: " + string(e)); }
            try { _ui._enable_select = false; } catch (e) { ntl_log("root", "[ntl] ntl_root_step.gml:21 failed to disable _enable_select: " + string(e)); }
            try { _ui._enable_confirm = false; } catch (e) { ntl_log("root", "[ntl] ntl_root_step.gml:22 failed to disable _enable_confirm: " + string(e)); }
        }
    }
}

// ★★★ Take over the official chapter selector (2026-09-30 rewrite: **non-destructive** + re-check every frame)
//   Why no more instance_destroy(): the official controls are shared —— obj_ui_choice is also used by the title menu
//   obj_screen_start, the save/settings screens and so on. The old version destroyed it together with the select screen, and the title menu then
//   referenced dead instances every frame; users hit this error:
//     ERROR in action number 1 of Step Event0 for object obj_screen_start:
//     Unable to find instance for object index 100008
//   —— that is what caused "a launch without a save errors out" and "the save screen buttons get scrambled".
//   Why re-check every frame: the old version used ntl_sel_taken / ntl_takeover_done as a one-shot guard; once the official hierarchy
//   gets rebuilt (room_restart, coming back to the hub from an in-chapter menu), we would never deactivate it again, so the official UI
//   came back and drew on top of us (user-measured: in the hub, pressing Enter 30 times in a row was silently ignored every time).
//   Now it does exactly one thing: deactivate the official instances **exclusive to the select screen** (instance_deactivate_object, without destroying them,
//   restorable at any time), and **leave obj_ui_choice completely alone**. Idempotent: re-checked every frame, logged only when the state changes.
// ★ 2026-10-03: the official "start screen" obj_screen_start is also included in the deactivation —— it is **the only sound source for the official move sound effect**
//   (gml_Object_obj_screen_start_Step_0.gml:33/:39 → audio_play_sound(7,50,0)). Deactivating it + playing the sound
//   ourselves (api/ntl_ui_sfx.gml) ⇒ one key press produces exactly one sound; and when returning from a chapter (returning_1, where the official code
//   does not create this screen at all, see obj_CHAPTER_SELECT_Create_0.gml:61-64) the sound effect still works as usual.
var _takeMine = ["obj_CHAPTER_SELECT", "obj_screen_select", "obj_screen_select_footer",
                 "obj_screen_select_list", "obj_ui_chapter", "obj_screen_start"];
if (!variable_global_exists("ntl_takeover_insts")) global.ntl_takeover_insts = 0;
if (!variable_global_exists("ntl_takeover_frame")) global.ntl_takeover_frame = global.ntl_frames;
var _takeNow = 0;

// ★ F-5 (t25 review): input switches on the official selector are written only when the instance **actually declares** them —
//   and they must be written **before deactivation**: GM's with() skips deactivated instances, so writing them after the deactivation loop below is as good as not writing
//   (the old version put with() after the deactivation loop, so every frame was a no-op). The official obj_CHAPTER_SELECT's Create event does not have these
//   variables (--probe-code verification in release-docs/BATCH-FIX-F2-F7.md), and the old version assigned directly ⇒ GM silently
//   created new variables: it looked like input was disabled but nothing was. The real first line of defense is instance_deactivate_object below
//   (once deactivated, its Step and its input do not run).
global.ntl_takeover_decl = 0;
with (_sel_obj)
{
    if (variable_instance_exists(id, "_input_enabled")) { _input_enabled = false; global.ntl_takeover_decl += 1; }
    if (variable_instance_exists(id, "_enable_select")) { _enable_select = false; global.ntl_takeover_decl += 1; }
    if (variable_instance_exists(id, "_enable_confirm")) { _enable_confirm = false; global.ntl_takeover_decl += 1; }
    if (variable_instance_exists(id, "_enable")) { _enable = false; global.ntl_takeover_decl += 1; }
    if (variable_instance_exists(id, "_active")) { _active = false; global.ntl_takeover_decl += 1; }
}
if (!variable_global_exists("ntl_takeover_decl_logged")) global.ntl_takeover_decl_logged = 0;
if (global.ntl_takeover_decl_logged == 0)
{
    global.ntl_takeover_decl_logged = 1;
    ntl_log("root", "[root] Input switches actually declared on the vanilla selector: " + string(global.ntl_takeover_decl)
        + " (variables not declared by vanilla were skipped per F-5, no longer created from nothing)");
}

for (var _takeI = 0; _takeI < array_length(_takeMine); _takeI += 1)
{
    var _takeOid = asset_get_index(_takeMine[_takeI]);
    if (_takeOid < 0) continue;
    var _takeN = instance_number(_takeOid);
    if (_takeN <= 0) continue;
    _takeNow += _takeN;
    try { instance_deactivate_object(_takeOid); } catch (e_take) { ntl_log("root", "[Warning] Deactivate " + _takeMine[_takeI] + " failed: " + string(e_take)); }
}
if (_takeNow > 0 && (_takeNow != global.ntl_takeover_insts || (global.ntl_frames - global.ntl_takeover_frame) > 60))
{
    ntl_log("root", "[root] Deactivated " + string(_takeNow) + " vanilla selector instances (non-destructive, recoverable with instance_activate_object)");
    global.ntl_takeover_insts = _takeNow;
    global.ntl_takeover_frame = global.ntl_frames;
}
// ★ F-6 (t25 review): the disposition of obj_ui_choice must go into the log —— it is a control shared by the title menu obj_screen_start
//   and the save/settings screens ⇒ we **never destroy it and never deactivate it** (the old version destroyed it, and the title menu then
//   referenced a dead instance every frame: Unable to find instance for object index 100008).
//   Here we only do **read-only** statistics (instance count + how many of them accept input), so that F-1 "does it contend for input with the official controls"
//   can be decided in a single real-machine run: any frame with "input-capable > 0" means an input contender really exists.
var _choiceObj = asset_get_index("obj_ui_choice");
var _choiceN = 0;
var _choiceIn = 0;
if (_choiceObj >= 0)
{
    var _choiceCnt = instance_number(_choiceObj);
    for (var _ci = 0; _ci < _choiceCnt; _ci += 1)
    {
        var _chc = instance_find(_choiceObj, _ci);
        if (_chc == noone) continue;
        _choiceN += 1;
        try { if (variable_instance_exists(_chc, "_input_enabled") && _chc._input_enabled == true) _choiceIn += 1; }
        catch (e_chc)
        {
            // A read-only stats failure does not affect the takeover; report it once (avoid spamming the log every frame)
            if (!variable_global_exists("ntl_choice_read_err"))
            {
                global.ntl_choice_read_err = 1;
                ntl_log("root", "[ntl] obj_ui_choice input state read failed (read-only stats, does not affect takeover): " + string(e_chc));
            }
        }
    }
}
if (!variable_global_exists("ntl_takeover_choice_n")) global.ntl_takeover_choice_n = -1;
if (!variable_global_exists("ntl_takeover_choice_in")) global.ntl_takeover_choice_in = -1;
if (_choiceN != global.ntl_takeover_choice_n || _choiceIn != global.ntl_takeover_choice_in)
{
    ntl_log("root", "[root] obj_ui_choice untouched (shared with the title menu / save UI): instances " + string(_choiceN)
        + ", of which " + string(_choiceIn) + " input-capable");
    global.ntl_takeover_choice_n = _choiceN;
    global.ntl_takeover_choice_in = _choiceIn;
}

var _pages = ntl_root_pages();
ntl_root_filter();

// ---- ★★★ User-reported fix (2026-10-03): after a chapter is selected, the selector accepts no operation any more ----
//   Trigger and release both live in the two external-chapter stages (the self-heal at the top + park exit + the cancel branch); here we only freeze.
//   While frozen we also do not accumulate key edges (ntl_key_reset): when the window is hidden / restored by the watcher,
//   a stale key-down edge must not become a navigation or another launch (historical incident: one Enter pulled two external engines in a row).
if (global.ntl_launch_locked == 1)
{
    if (global.ntl_launch_locked_n == 0)
    {
        ntl_log("root", "[root] Chapter selected: selector input frozen (restored automatically on return to the selector)");
    }
    global.ntl_launch_locked_n += 1;
    ntl_key_reset();
    return 0;
}

// ---- Search mode ----
if (global.ntl_ch_search_mode == 1)
{
    // Per-key scanning (does not rely on keyboard_string, which the game occupies)
    // ★ t38: the character scan runs **only once per frame in the console-closed branch of api/events/Step_1.gml**, and this code consumes the frame cache.
    //   Calling ntl_kb_scan() again inside this function (which is exactly what this place did before the change, see the note at api/events/Step_1.gml:342-347)
    //   would read prev already reset in the same frame (the key-down edge is always false) ⇒ there would never be any characters;
    //   the cache is rewritten every frame by Step_1 (emptied while the console is open / an external chapter is idling), and it is cleared right after consumption here,
    //   guaranteeing that the same batch of characters is not counted again over multiple frames.
    // ★ t39 F-3 (1.0.1): guard with is_string before reading; when the cache has been written as a non-string from outside we no longer stringify odd text.
    //   ★ t39 F-2 (1.0.1 decision): **do not change it to accumulate**. Single consumption / clearing is a hard constraint of t38 acceptance ③④
    //   (api/events/Step_1.gml rewrites the cache every frame and this place clears it right after consumption); changing it to accumulate reopens the "same batch counted over multiple frames" hole;
    //   the cost is that keys pressed on the frame search mode closes are dropped (only occasional with extremely fast repeated presses, low risk).
    var _ks = "";
    if (variable_global_exists("ntl_kb_frame_chars") && is_string(global.ntl_kb_frame_chars)) _ks = global.ntl_kb_frame_chars;
    global.ntl_kb_frame_chars = "";   // consumed only once per frame
    if (string_length(_ks) > 0)
    {
        global.ntl_ch_search += _ks;
        keyboard_string = "";
        ntl_root_filter();
    }
    if (ntl_key_fire(8, 400000, 60000) == 1)     // Backspace
    {
        var _len = string_length(global.ntl_ch_search);
        if (_len > 0) global.ntl_ch_search = string_copy(global.ntl_ch_search, 1, _len - 1);
        ntl_root_filter();
    }
    // Only Esc exits search (the keyword is kept and the filter stays in effect)
    if (ntl_key_fire(27, 0, 0) == 1)
    {
        global.ntl_ch_search_mode = 0;
        keyboard_string = global.ntl_ch_search;   // keyword kept, not synced to the game
        keyboard_clear(vk_escape);
        return 1;
    }
    // Enter can still enter the selected chapter (leave search mode first)
    if (ntl_key_fire(13, 0, 0) == 1)
    {
        global.ntl_ch_search_mode = 0;
        keyboard_string = "";
        keyboard_clear(vk_enter);
        // fall through to the navigation logic below to handle the Enter
    }
    else
    {
        return 1;   // in search mode other keys do not trigger navigation
    }
}

// ---- Navigation ----
// ★ **skip empty slots** when cycling (slots 6/7 are "no content"; the old logic hard-coded 7 slots and would stop on them)
//   uses the same API as the draw code, ntl_root_page_items(page): 7 slots → chapter index (-1 = empty slot)
if (ntl_key_fire(38, 250000, 90000) == 1)        // Up
{
    ntl_ui_sfx("move");   // ★ Play the sound ourselves, without relying on the official start screen (api/ntl_ui_sfx.gml)
    var _itU = ntl_root_page_items(global.ntl_ch_page);
    if (array_length(_itU) < 7)
    {
        global.ntl_ch_sel -= 1;
        if (global.ntl_ch_sel < 0) global.ntl_ch_sel = 6;
    }
    else
    {
        var _sU = global.ntl_ch_sel;
        var _skippedU = 0;
        for (var _gU = 0; _gU < 7; _gU += 1)
        {
            var _pU = _sU;
            _sU -= 1;
            if (_sU < 0) _sU = 6;
            var _ixU = _itU[_sU];
            if (_ixU >= 0)
            {
                var _mU = global.ntl_ch[_ixU];
                // has content = deployed (enabled) or an external engine chapter (same criterion as draw)
                // fix 2026-09-29: the old condition treated everything "non-official" as having content, so an undeployed parallel timeline
                //   (enabled=0 / kind=timeline, drawn as grey "no content") would stop the cursor and pressing Enter did nothing.
                var _kU = string(ds_map_find_value(_mU, "kind"));
                if (ds_map_find_value(_mU, "enabled") == 1 || (_kU != "official" && _kU != "timeline")) break;
            }
            _skippedU += 1;
        }
        if (_skippedU > 0) ntl_log("root", "[root] Move up skipped " + string(_skippedU) + " empty slots");
        global.ntl_ch_sel = _sU;
    }
}
if (ntl_key_fire(40, 250000, 90000) == 1)        // Down
{
    ntl_ui_sfx("move");   // ★ Play the sound ourselves (api/ntl_ui_sfx.gml)
    var _itD = ntl_root_page_items(global.ntl_ch_page);
    if (array_length(_itD) < 7)
    {
        global.ntl_ch_sel += 1;
        if (global.ntl_ch_sel > 6) global.ntl_ch_sel = 0;
    }
    else
    {
        var _sD = global.ntl_ch_sel;
        var _skippedD = 0;
        for (var _gD = 0; _gD < 7; _gD += 1)
        {
            _sD += 1;
            if (_sD > 6) _sD = 0;
            var _ixD = _itD[_sD];
            if (_ixD >= 0)
            {
                var _mD = global.ntl_ch[_ixD];
                // has content = deployed (enabled) or an external engine chapter (same criterion as draw)
                // fix 2026-09-29: same as the up move, an undeployed parallel timeline no longer stops the cursor.
                var _kD = string(ds_map_find_value(_mD, "kind"));
                if (ds_map_find_value(_mD, "enabled") == 1 || (_kD != "official" && _kD != "timeline")) break;
            }
            _skippedD += 1;
        }
        if (_skippedD > 0) ntl_log("root", "[root] Move down skipped " + string(_skippedD) + " empty slots");
        global.ntl_ch_sel = _sD;
    }
}
if (ntl_key_fire(37, 250000, 120000) == 1)        // Left
{
    ntl_ui_sfx("move");   // ★ The page-flip sound is also played by us (the official code uses sound 7 as well)
    global.ntl_ch_page -= 1;
    if (global.ntl_ch_page < 0) global.ntl_ch_page = _pages - 1;
}
if (ntl_key_fire(39, 250000, 120000) == 1)        // Right
{
    ntl_ui_sfx("move");   // ★ The page-flip sound is also played by us
    global.ntl_ch_page += 1;
    if (global.ntl_ch_page >= _pages) global.ntl_ch_page = 0;
}

// ---- Search toggle ----
if (ntl_key_fire(70, 0, 0) == 1)        // F
{
    global.ntl_ch_search_mode = 1;
    keyboard_string = global.ntl_ch_search;
    return 1;
}

// ---- Language switch (L: cycles zh → external language pack → en)----
if (ntl_key_fire(76, 0, 0) == 1)        // L
{
    ntl_root_lang_cycle();
    return 1;
}

// ---- Quit the game (Esc: first press prompts, a second press within 3 seconds really quits)----
// ★ t35 F5 (t30 real machine ③): the window used to be **hard-coded at 90 frames** —— with vanilla chapter1's room_speed=30 that is ≈3 seconds,
//   but when the 60 FPS difference layer (mods/60fps_layer) is active room_speed=60 (measured in docs/PIPELINE.md:566
//   `room_speed=60 fps=60`) ⇒ the window shrank to ≈1.5 seconds: t30 log lines 1604/1605/1606/1607 are exactly
//   the four-in-a-row "confirm → timeout → confirm → timeout", two Esc presses about 2 seconds apart both fell outside the window and the game did not quit.
//   Now it converts by **the actual frame rate**: window frames = max(1, round(_qsecs × fps)), ≈3 seconds at any frame rate.
// ★ 1.0.1 review (t36 F-1): the review worried about "arm and the countdown in the same frame" ⇒ the window would only be N-1 frames; it is not:
//   the arm branch returns at "keyboard_clear(vk_escape); return 1;", and the countdown block does not execute at all on the arm frame
//   ⇒ usable window = N frames (N = max(1, round(3 × fps))) plus the arm frame itself, always ≥ the nominal 3 seconds (30fps ≈ 3.03s).
//   Conclusion: the countdown logic is unchanged; the nominal "3 seconds" is a conservative figure (the claim of 30fps 2.97s / 60fps 2.98s does not hold).
if (!variable_global_exists("ntl_quit_armed")) global.ntl_quit_armed = 0;
if (!variable_global_exists("ntl_quit_frames")) global.ntl_quit_frames = 0;
if (!variable_global_exists("ntl_quit_pending")) global.ntl_quit_pending = 0;
if (ntl_key_fire(27, 0, 0) == 1)        // Esc
{
    if (global.ntl_quit_pending == 0)
    {
        // actual frame rate (the fallback matches api/ntl_console_action.gml:112-114: anything abnormal/non-positive counts as 30)
        var _qfps = 30;
        try { _qfps = game_get_speed(gamespeed_fps); } catch (e_qfps) { _qfps = 30; }
        if (!is_real(_qfps) || _qfps <= 0) _qfps = 30;
        if (global.ntl_quit_armed == 1)
        {
            global.ntl_quit_armed = 0;
            // "Quitting the game…" is also converted by the actual frame rate (24 hard-coded frames is only 0.4 seconds at 60 fps, too short to see)
            global.ntl_quit_pending = max(1, round(0.8 * _qfps));
            ntl_log("root", "[root] Player confirmed quitting (double Esc)");
        }
        else
        {
            var _qsecs = 3;                       // the single source of truth for the duration: window, log and hint all derive from it
            global.ntl_quit_armed = 1;
            global.ntl_quit_frames = max(1, round(_qsecs * _qfps));
            var _qmsg = "[root] Quit confirmation: " + string(_qsecs) + " seconds left to press Esc again and quit (window " + string(global.ntl_quit_frames) + " frames @ " + string(_qfps) + " fps)";
            ntl_log("root", _qmsg);
        }
    }
    keyboard_clear(vk_escape);
    return 1;
}
if (global.ntl_quit_armed == 1)
{
    global.ntl_quit_frames -= 1;
    if (global.ntl_quit_frames <= 0)
    {
        global.ntl_quit_armed = 0;
        ntl_log("root", "[root] Quit confirmation timed out (cancelled)");
    }
}
if (global.ntl_quit_pending > 0)
{
    global.ntl_quit_pending -= 1;
    if (global.ntl_quit_pending <= 0)
    {
        ntl_log("root", "[root] Quitting the game");
        game_end();
    }
}

// ---- Confirm ----
// The official chapter selector has been **deactivated** by us (non-destructive takeover, restorable with instance_activate_object, see this file
//   :170-262) → Enter/Z can no longer be taken away, and both normal and external chapters can be entered directly with Enter/Z
if (ntl_key_fire(13, 0, 0) == 1 || ntl_key_fire(90, 0, 0) == 1)
{
    // ★★★ User-reported fix (2026-10-03): **the chapter-select confirm sound no longer plays** —— there should be no sound effect after choosing a chapter.
    //   This used to play ntl_ui_sfx("confirm") first (the reason then: an external chapter parks (mutes) immediately + hides the window,
    //   so placed after ntl_root_launch it would not be heard); now the sound is removed entirely and the confirm key only launches.
    //   A hint sound is played only when "the launch did not really happen": for a chapter with no content see the not-enabled branch in api/ntl_root_launch.gml.
    //   The ntl_ui_sfx("move") for up/down and paging (this file :548/:582/:614/:620) is unaffected.
    // ★★★ User-reported fix (2026-10-03): from this moment on the selector responds to no operation,
    //   until we return to the selector (park exits) or this launch is cancelled (see the self-heal at the top of the file + :86-95 / :38-46).
    global.ntl_launch_locked = 1;
    global.ntl_launch_locked_n = 0;
    ntl_root_launch(global.ntl_ch_sel);
    // ★ User-reported fix (2026-10-03): right after launching, clear the Enter/Z key-down edge and the pressed state.
    //   Measured incident: after the external chapter request was written the window was hidden by the watcher, and GM pauses while the window is hidden ⇒ this press
    //   stayed in the key state, and when park ended and the window was restored it **triggered another launch** (one Enter pulled two
    //   external engines in a row: after Kanacole, Frostveil also showed up in the log). ntl_key_reset clears our own edge table,
    //   keyboard_clear clears the GM state (same pattern as :195 / :380).
    keyboard_clear(vk_enter);
    keyboard_clear(90);
    ntl_key_reset();
    return 1;
}
return 1;
