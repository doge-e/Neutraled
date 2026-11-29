// ★ Agent mode (P1): must come **before all input handling** -- when exclusive, this function decides which side owns this frame's input;
//   and the external-chapter resident branch below returns early at :20, so the agent channel must not be skipped by it.
try { ntl_agent_tick(); } catch (e_agent) { }

// ★★★ Resident wait (an external chapter is running and the game window is hidden): return **before all input handling**.
//   ⚠ The position matters: it must come before all input handling (**console/F2/chapter select**) --
//     it used to sit in the second half of the file (line 244) and the keys had already been eaten by the code above, so "input leaked into the selector" (measured by the user).
//   The return detection (external-exited.txt) lives in ntl_root_step's resident branch, so it must still be called.
var _ntl_extOn = (variable_global_exists("ntl_ext_running") && global.ntl_ext_running == 1);
if (!_ntl_extOn)
{
    // ★ The "external engine is running" flag written by the watcher: if the request did not originate in this process (an external write request / state lost on a restart),
    //   this used to not be blocked -> typing in Kristal **leaked into the chapter selector** (measured by the user, and reproduced again this time).
    try { if (file_exists(ntl_rt_path("external-running.txt"))) _ntl_extOn = true; } catch (e) { _ntl_extOn = false; }
}
if (_ntl_extOn)
{
    // The resident branch relies on ntl_root_step to detect the return flag; when it is merely "occupied externally", blocking input is enough
    // ★ t38 (frame cache ownership): this frame **will not** run the character scan below (this function returns early at :20),
    //   and :19 calls ntl_root_step() => the cache must be cleared first, otherwise the search box consumes
    //   characters left over from the frame "before the external chapter took over" (and they can even be counted again across several frames).
    global.ntl_kb_frame_chars = "";
    if (variable_global_exists("ntl_ext_running") && global.ntl_ext_running == 1) ntl_root_step();
    return 0;
}

// ★ game_change watchdog (2026-09-30): retry in escalating steps when a chapter switch silently fails.
//   It must run every frame and in **every process** (both root and chapter processes call game_change) -- see api/ntl_chg_watch.gml.
try { ntl_chg_watch(); } catch (e_chgw) { ntl_log("auto", "[chg] ntl_chg_watch exception: " + string(e_chgw)); }

// obj_ntl_core :: Step -- every frame: console input -> event broadcast -> room polling
// ★ Console toggle: F2 (113)
//    Lesson learned: the BeginStep event is not called in this project (measured); keyboard_check_direct is unreliable for a real keyboard.

if (!variable_global_exists("ntl_console_open")) global.ntl_console_open = false;
if (!variable_global_exists("ntl_console_input")) global.ntl_console_input = "";
if (!variable_global_exists("ntl_console_tick")) global.ntl_console_tick = 0;
if (!variable_global_exists("ntl_key_lastlog")) global.ntl_key_lastlog = 0;
if (!variable_global_exists("ntl_console_openkey_last")) global.ntl_console_openkey_last = 0;
if (!variable_global_exists("ntl_console_histkey_last")) global.ntl_console_histkey_last = 0;

// ---------- 1) F2 detection ----------
// ⚠ Use only keyboard_check_direct (hardware state, cannot be cleared) + our own edge tracking --
//   pressed/down read GM key state, which DELTARUNE clears every frame with keyboard_clear_all; the symptom is "it takes several presses to open"
// ⚠ It must go through ntl_has_focus(): keyboard_check_direct is hardware state, so pressing F2 in another window while the game is in the background
//   would also count as "open the console" (measured by the user). ntl_key_fire also tracks the press edge itself (it no longer relies on pressed, which gets cleared).
var _openKey = (ntl_has_focus() == 1 && ntl_key_fire(113, 0, 0) == 1) ? 113 : 0;

// Diagnostics: log detected keys (at most once every 30 frames)
global.ntl_console_tick += 1;
if (_openKey != 0 && (global.ntl_console_tick - global.ntl_key_lastlog) > 30)
{
    global.ntl_key_lastlog = global.ntl_console_tick;
    ntl_log("console", "[Key] F2 detected (pressed=" + string(keyboard_check_pressed(113)) +
            " down=" + string(keyboard_check(113)) +
            " direct=" + string(keyboard_check_direct(113)) + ")");
}

// Toggle (triggered on the press edge)
if (_openKey != 0 && global.ntl_console_openkey_last == 0)
{
    global.ntl_console_open = !global.ntl_console_open;
    global.ntl_console_input = "";
    ntl_key_reset();   // Keys already held at the moment of the toggle do not count as a new press (otherwise opening the console immediately scrolls a line / deletes a character)
    keyboard_string = "";
    keyboard_lastchar = "";
    ntl_log("console", "Console " + (global.ntl_console_open ? "opened" : "closed"));
}
global.ntl_console_openkey_last = _openKey;

// ---------- 1.5) Per-frame driver for power commands ----------
//   god healing / single-frame stepping while frozen / watch variable tracking
//   (the bind key check had **never been called** before -- hooking it up here as well, otherwise the bind command is dead)
if (global.ntl_console_open) ntl_console_binds_check();
// ★ 2026-09-28 fix for a measured crash (god crashed the game): power_tick contains power effects that apply every frame (god filling HP to max, etc.),
//   and it runs inside the Step event -- the try/catch in ntl_console_exec cannot catch it here, so any throw makes the game
//   show a Code Error and die outright. This adds another catch layer: on failure it only writes a log line + says something in the console, and the game keeps running.
try { ntl_console_power_tick(); }
catch (e)
{
    ntl_log("power", "power_tick failed (caught, game continues): " + string(e));
    try { ntl_console_log(ntl_ts("msg.cmd_error", [ntl_err_text(e)])); ntl_console_log(ntl_t("msg.cmd_error_hint")); } catch (e2) {}
}

// ---------- 2) Console open: read input + block the game ----------
var _foc = (global.ntl_console_open == 1) ? ntl_has_focus() : 0;   // the console reads no keys while it is unfocused
if (global.ntl_console_open)
{
    // ★ t38 (frame cache ownership): while the console is open **the selector must receive no characters** -- clear the frame cache explicitly.
    //   (this frame's characters are consumed by ntl_kb_scan() at :266 below for the console itself; ntl_root_step also
    //    returns early because the console is open; this keeps the invariant that "every path that does not go through the usual character fetch point at :349 clears it".)
    global.ntl_kb_frame_chars = "";
    // ===== Scroll browsing (↑/↓ line by line, PgUp/PgDn page, Home/End jump to top/bottom) =====
    // ⚠ The Ctrl/Shift check must use keyboard_check_direct -- keyboard_check gets cleared to 0,
    //   so _ctrl is always false -> "Ctrl+↑ does not bring up command history" (measured by the user); Shift fast scrolling fails the same way.
    var _ctrl = (_foc == 1) && (keyboard_check_direct(vk_control) || keyboard_check_direct(vk_rcontrol));
    var _sh = (_foc == 1) && (keyboard_check_direct(vk_shift) || keyboard_check_direct(vk_rshift));
    // While Ctrl is held, ↑/↓ mean "history", not "scroll" -- otherwise Ctrl+↑ scrolls the view and the input line stays empty (the "scrolling broke" the user measured)
    if (!_ctrl)
    {
        if ((_foc == 1) && (keyboard_check_pressed(vk_up) || keyboard_check_direct(vk_up)))
        {
            if (_sh) global.ntl_console_scroll += 10;      // Shift+↑ fast scroll
            else global.ntl_console_scroll += 1;
            global.ntl_console_autoscroll = (global.ntl_console_scroll == 0) ? 1 : 0;
        }
        if ((_foc == 1) && (keyboard_check_pressed(vk_down) || keyboard_check_direct(vk_down)))
        {
            if (_sh) global.ntl_console_scroll -= 10;
            else global.ntl_console_scroll -= 1;
            if (global.ntl_console_scroll <= 0) { global.ntl_console_scroll = 0; global.ntl_console_autoscroll = 1; }
        }
    }
    // ★ 2026-09-28 measured fix: page/jump-to-top used a hard-coded 14 lines, but the displayed line count can be changed by style lines (5-30).
    //   with 10 lines set, one PgUp scrolled 14 lines and Home could not reach the real top (measured: the indicator stopped at [139/143]).
    //   This now follows the current displayed line count everywhere.
    var _pg = variable_global_exists("ntl_console_lines_shown") ? global.ntl_console_lines_shown : 14;
    if (ntl_key_fire(vk_pageup, 0, 0) == 1)  { global.ntl_console_scroll += _pg; global.ntl_console_autoscroll = 0; }
    if (ntl_key_fire(vk_pagedown, 0, 0) == 1)
    {
        global.ntl_console_scroll -= _pg;
        if (global.ntl_console_scroll <= 0) { global.ntl_console_scroll = 0; global.ntl_console_autoscroll = 1; }
    }
    if (ntl_key_fire(vk_home, 0, 0) == 1)
    {
        var _ln = ds_list_size(global.ntl_console_lines);
        global.ntl_console_scroll = max(0, _ln - _pg);
        global.ntl_console_autoscroll = 0;
    }
    if (ntl_key_fire(vk_end, 0, 0) == 1) { global.ntl_console_scroll = 0; global.ntl_console_autoscroll = 1; }
    // Mouse wheel
    // ★ 2026-09-28 real-machine fix (two places):
    //   ① The direction was inverted (mouse_wheel_down() - mouse_wheel_up()) -- scrolling down showed older lines,
    //      while scrolling up went back to the newest line; people expect "scroll up = see older content", the same as the ↑ key, so it is now up - down.
    //   ② Scrolling did not turn off autoscroll -- any new log entry immediately yanked the view back to the bottom,
    //      so scrolling was pointless; now leaving the bottom switches to manual and returning to the bottom hands it back to auto.
    var _mw = (_foc == 1) ? (mouse_wheel_up() - mouse_wheel_down()) : 0;
    if (_mw != 0)
    {
        global.ntl_console_scroll += _mw * 3;
        if (global.ntl_console_scroll <= 0) { global.ntl_console_scroll = 0; global.ntl_console_autoscroll = 1; }
        else global.ntl_console_autoscroll = 0;
    }

    // ===== Command history (Ctrl+↑/↓) =====
    // Track the edge ourselves (direct + prev) -- keyboard_check_pressed gets cleared by keyboard_clear_all, and holding the key repeats every frame
    var _upNow = (_foc == 1) && keyboard_check_direct(vk_up);
    var _dnNow = (_foc == 1) && keyboard_check_direct(vk_down);
    if (_ctrl)
    {
        var _hist = global.ntl_console_history;
        var _hn = array_length(_hist);
        if (_hn > 0)
        {
            var _moved = 0;
            if (_upNow && global.ntl_console_histkey_last != 1)
            {
                global.ntl_console_hist_idx = min(global.ntl_console_hist_idx + 1, _hn);
                _moved = 1;
            }
            if (_dnNow && global.ntl_console_histkey_last != 2)
            {
                global.ntl_console_hist_idx = max(global.ntl_console_hist_idx - 1, 0);
                _moved = 1;
            }
            if (_moved == 1)
            {
                var _idx = _hn - global.ntl_console_hist_idx;
                if (global.ntl_console_hist_idx == 0) global.ntl_console_input = "";
                else if (_idx >= 0 && _idx < _hn) global.ntl_console_input = string(_hist[_idx]);
            }
        }
    }
    global.ntl_console_histkey_last = _upNow ? 1 : (_dnNow ? 2 : 0);

    // ===== Tab completion ===== (completes command names)
    if (ntl_key_fire(vk_tab, 0, 0) == 1)
    {
        if (!variable_global_exists("ntl_console_tab_idx")) { global.ntl_console_tab_idx = 0; global.ntl_console_tab_key = ""; }
        var _cur = global.ntl_console_input;
        if (string_length(_cur) > 0)
        {
            var _done = 0;
            if (variable_global_exists("ntl_console_cmds"))
            {
                var _ck = ntl_dsmap_keys(global.ntl_console_cmds);
                var _ms = [];
                var _lc = string_lower(_cur);
                for (var _ci = 0; _ci < array_length(_ck); _ci += 1)
                {
                    var _cname = string(_ck[_ci]);
                    if (string_pos(_lc, string_lower(_cname)) == 1) array_push(_ms, _cname);
                }
                var _mn = array_length(_ms);
                // Insertion sort (does not depend on whether this run time has array_sort) -> the candidate order is always the same
                for (var _ai = 1; _ai < _mn; _ai += 1)
                {
                    var _av = _ms[_ai];
                    var _aj = _ai - 1;
                    while (_aj >= 0 && string_lower(_ms[_aj]) > string_lower(_av)) { _ms[_aj + 1] = _ms[_aj]; _aj -= 1; }
                    _ms[_aj + 1] = _av;
                }
                if (_mn == 1)
                {
                    global.ntl_console_input = _ms[0] + " ";      // Single candidate: complete it + a space (so arguments can be typed next)
                    global.ntl_console_tab_idx = 0;
                    global.ntl_console_tab_key = "";
                    _done = 1;
                }
                else if (_mn > 1)
                {
                    // ★ Anti-usability fix: this used to take the first match in ds_map key order -- with several candidates for one prefix
                    //   the result was random ("s" could complete to saves or to style) and unpredictable.
                    //   Now: complete up to the common prefix first; if already at it, cycle through the candidates and list them.
                    var _cp = _ms[0];
                    for (var _mi = 1; _mi < _mn; _mi += 1)
                    {
                        var _other = _ms[_mi];
                        var _keep = "";
                        var _lim = min(string_length(_cp), string_length(_other));
                        for (var _li = 1; _li <= _lim; _li += 1)
                        {
                            if (string_char_at(string_lower(_cp), _li) != string_char_at(string_lower(_other), _li)) break;
                            _keep += string_char_at(_cp, _li);
                        }
                        _cp = _keep;
                    }
                    if (string_lower(_cp) != _lc)
                    {
                        global.ntl_console_input = _cp;
                        global.ntl_console_tab_idx = 0;
                        global.ntl_console_tab_key = "";
                    }
                    else
                    {
                        if (global.ntl_console_tab_key != _lc) { global.ntl_console_tab_idx = 0; global.ntl_console_tab_key = _lc; }
                        else global.ntl_console_tab_idx = (global.ntl_console_tab_idx + 1) mod _mn;
                        global.ntl_console_input = _ms[global.ntl_console_tab_idx];
                        var _list = "";
                        for (var _mi2 = 0; _mi2 < _mn; _mi2 += 1)
                        {
                            if (_mi2 == global.ntl_console_tab_idx) _list += "[" + _ms[_mi2] + "]";
                            else _list += _ms[_mi2];
                            if (_mi2 < _mn - 1) _list += "  ";
                        }
                        ntl_console_log(ntl_ts("tab.cands", [string(_mn), _list]));
                    }
                    _done = 1;
                }
            }
            // Not a command name -> complete a file path (for the run command)
            if (_done == 0 && string_pos("run ", _cur) == 1)
            {
                var _files = ntl_file_list(program_directory + "Neutraled/scripts/", "*.ntlcmd");
                if (array_length(_files) > 0)
                {
                    var _nm = string_replace(string(_files[0]), ".ntlcmd", "");
                    global.ntl_console_input = "run " + _nm;
                }
            }
        }
        else
        {
            // Tab on empty input shows a hint
            ntl_console_log(ntl_t("msg.see_help"));
        }
    }

    // ===== Character input ===== (after the scroll keys, so the arrow keys are not taken as characters) =====
    var _typed = ntl_kb_scan();
    if (string_length(_typed) > 0) global.ntl_console_input += _typed;

    // ===== Function keys ===== (each checked independently, no else-if chain)
    // Order: Enter first (submit), then Esc, the rest are independent
    var _hitEnter = (ntl_key_fire(vk_enter, 0, 0) == 1);
    // ⚠ Esc must fall back to keyboard_check_direct like Enter/Up/Down:
    //   injected keys (test scripts using keybd_event) and the keyboard_clear(vk_escape) at the end of this branch wipe out the pressed edge,
    //   with the measured result that Esc could not close the console (the fulltest-game console-root assertion for closed failed, 2026-09-26).
    var _hitEsc   = (ntl_key_fire(vk_escape, 0, 0) == 1);
    // ★ Backspace: its own press edge + **auto-repeat while held** (one character deleted every 0.06s after the first 0.4s).
    //   The old implementation used keyboard_check_pressed/keyboard_check -- the former got cleared by keyboard_clear_all ("pressed but nothing deleted"),
    //   the latter did not repeat while held ("holding it cannot delete continuously"); both were reported by the user.
    var _hitBack  = (ntl_key_fire(vk_backspace, 400000, 60000) == 1);
    var _hitF1    = (ntl_key_fire(vk_f1, 0, 0) == 1);

    if (_hitEnter || _hitEsc) global.ntl_console_input2 = global.ntl_console_input;   // placeholder, keeps the structure

    if (_hitEnter && string_length(string_trim(global.ntl_console_input)) == 0)
    {
        // Enter on an empty input buffer (or only spaces): **do nothing** -- do not submit, do not clear the screen, do not write a log line.
        // (user feedback: the old code submitted an empty command for an empty buffer too)
        _hitEnter = 0;
    }

    if (_hitEnter)
    {
        var _cmd = global.ntl_console_input;
        global.ntl_console_input = "";
        global.ntl_console_scroll = 0;                 // back to the bottom after execution
        global.ntl_console_autoscroll = 1;
        if (string_length(_cmd) > 0)
        {
            var _h = global.ntl_console_history;
            if (array_length(_h) == 0 || string(_h[array_length(_h) - 1]) != _cmd)
            {
                array_push(_h, _cmd);
                if (array_length(_h) > 100) array_delete(_h, 0, 1);
            }
            global.ntl_console_history = _h;
            global.ntl_console_hist_idx = 0;
            ntl_console_exec(_cmd);
        }
        else ntl_console_log(">");
    }
    else if (_hitEsc)
    {
        global.ntl_console_open = false;
        global.ntl_console_input = "";
        ntl_console_capture(false);
        keyboard_clear(vk_escape);   // do not leak this Esc to the game (it opens the pause menu in a chapter)
        ntl_log("console", "Console closed (Esc)");
    }
    else if (_hitBack)
    {
        var _l = string_length(global.ntl_console_input);
        if (_l > 0) global.ntl_console_input = string_copy(global.ntl_console_input, 1, _l - 1);
    }
    else if (_hitF1)
    {
        ntl_console_exec("help");
    }

    // Block game input
    global.kbdBlocked = true;
    keyboard_clear(vk_enter);
    keyboard_clear(vk_escape);
    keyboard_clear(vk_backspace);
    keyboard_clear(vk_up);
    keyboard_clear(vk_down);
    keyboard_string = "";
    keyboard_lastchar = "";
}
else
{
    global.kbdBlocked = false;
    // ★★ t38 fix (the root cause of the search box not accepting characters): do the **character** scan only once per frame --
    //   the old code only called ntl_kb_scan(true) here to reset, writing the current hardware state of A-Z / 0-9 / the numpad / punctuation
    //   into global.ntl_kb_prev; then ntl_root_step() at the end of this function, in search mode,
    //   called ntl_kb_scan() again (api/ntl_root_step.gml:274 before the change) with _was already equal to _now => the press edge was always false,
    //   so the search box received not a single character (the same with a real keyboard and with synthetic keys).
    //   Now: scan first and put the characters in the frame cache (consumed by ntl_root_step's search branch), then reset prev.
    //   The reset call and its meaning are unchanged (the first frame with the console open does not treat held keys as new input).
    global.ntl_kb_frame_chars = ntl_kb_scan();
    ntl_kb_scan(true);
}

// ===== Original Step content follows =====
global.ntl_frames += 1;

// ===== F5 wiring: intro skip + live hot reload =====
// ★ Intro skip (config: auto_skip_intro / skip_legend / skip_logo)
//   When off, this does 3 ds_map lookups per frame and no string/disk work at all
if (variable_global_exists("ntl_cfg") && is_real(global.ntl_cfg) && ds_exists(global.ntl_cfg, ds_type_map))
{
    var _skipOn = 0;
    if (ds_map_find_value(global.ntl_cfg, "auto_skip_intro") == 1) _skipOn = 1;
    else if (ds_map_find_value(global.ntl_cfg, "skip_legend") == 1) _skipOn = 1;
    else if (ds_map_find_value(global.ntl_cfg, "skip_logo") == 1) _skipOn = 1;
    if (_skipOn == 1)
    {
        try { ntl_skip_intro(); } catch (e) { ntl_log("skip", "[Error] ntl_skip_intro exception: " + string(e)); }
    }
}

// ★ Hot reload: ntl_hotreload_check only does a file_exists every 60 frames internally (no disk IO every frame)
try { ntl_hotreload_check(); } catch (e) { ntl_log("hot", "[Error] ntl_hotreload_check exception: " + string(e)); }

// ★ mod script loading (deferred to frame 2, when every system is ready)
//   It lives here rather than in ntl_live_init because the Step event is verified to work
if (global.ntl_frames == 2 && !variable_global_exists("ntl_mod_scripts_done"))
{
    global.ntl_mod_scripts_done = 1;
    ntl_log("live", "★★★★★ Loading mod scripts inside STEP ★★★★★");
    try
    {
        var _n3 = ntl_mod_scripts_load();
        ntl_log("live", "[Step] mod scripts loaded: " + string(_n3) + " total");
        // ★ Broadcast on_init again only when this frame **really** loaded new mods:
        //   ntl_live_init() already broadcast it once during Create, and an unconditional second broadcast would run the same on_init twice per process
        //   (real-machine measurement: the same Lua on_init appeared twice, and a mod that calls ntl_hook() in on_init subscribed twice).
        if (_n3 > 0)
        {
            ntl_live_emit("on_init", 0);
            ntl_log("live", "[Step] on_init broadcast (loaded " + string(_n3) + " new mods this frame)");
        }
        else ntl_log("live", "[Step] no new mods this frame, skipping the duplicate on_init broadcast");
    }
    catch (e2) { ntl_log("live", "[Step] mod script loading exception: " + string(e2)); }
}

// Apply text overrides after the first frame (the language table is loaded by then)
if (!global.ntl_ready && global.ntl_frames > 1)
{
    global.ntl_ready = true;
    var _n = ntl_apply_lang_overrides();
    ntl_log("core", "lang overrides applied: " + string(_n));
    ntl_emit("on_ready", []);
    ntl_live_emit("on_ready", 0);
}

// Room change
if (room != global.ntl_room_last)
{
    var _old = global.ntl_room_last;
    global.ntl_room_last = room;
    ntl_emit("on_room_load", [room, _old]);
    ntl_live_emit("on_room_load", room);

    // ★ F5 wiring: flush shared data changed through ntl_mod_data_set when the room changes
    //   The consumer ntl_mod_data_save.gml:3 checks global.ntl_mod_data_dirty first:
    //   it returns 0 straight away when nothing changed -- so this produces no disk IO and is not called every frame.
    try { ntl_mod_data_save(); }
    catch (e) { ntl_log("mod", "[Shared data] Auto-save failed: " + string(e)); }
}

// ★ Flush persistent data promptly: ntl_mod_data_set only sets the dirty flag, and ntl_mod_data_save used to be called only on a room change;
//   if the player quits without changing rooms, flags such as persistOnce (fires once across restarts) are lost (real-machine measurement: the key was missing from mods-shared.json after it fired).
//   After the dirty flag is set, wait at most 20 frames before writing, so "set every frame" paths such as settings-panel sync do not cause per-frame IO.
if (variable_global_exists("ntl_mod_data_dirty") && global.ntl_mod_data_dirty == 1)
{
    if (!variable_global_exists("ntl_mod_data_save_wait")) global.ntl_mod_data_save_wait = 20;
    global.ntl_mod_data_save_wait -= 1;
    if (global.ntl_mod_data_save_wait <= 0)
    {
        global.ntl_mod_data_save_wait = 20;
        try { ntl_mod_data_save(); }
        catch (e_sd) { ntl_log("mod", "[Shared data] Periodic save failed: " + string(e_sd)); }
    }
}
else
{
    global.ntl_mod_data_save_wait = 20;
}

// Mod settings: the panel is a page of the game's submenu 51 (the native second-level menu channel), and its keys live in obj_darkcontroller's
// injected code (builder/Injector.cs). Only the timer and state sync run here.
ntl_modmenu_step();

// Top-level chapter UI
if (variable_global_exists("ntl_ext_launching") && global.ntl_ext_launching == 1 && !variable_global_exists("ntl_probe_step1")) { global.ntl_probe_step1 = 1; ntl_log("ext", "[ext] Step_1 probe: Step_1 is still running after the external chapter request"); }
// ★ Run the chapter selector logic only in the root process: in a chapter process it steals input and our UI interferes with the save screen
if (ntl_is_root() == 1)
{
    ntl_autoskip();  // Auto-skip the chapter selector per config (including external-engine chapters)
    ntl_root_step();

    // ★ Audio diagnostics (on when config: audio_sniff==1; off by default with zero cost for normal play)
    //   Purpose: track down "selector sound effects disappear after returning from an external chapter" -- see api/ntl_audio_report.gml
    if (variable_global_exists("ntl_cfg"))
    {
        if (ds_map_find_value(global.ntl_cfg, "audio_sniff") == 1)
        {
            try { ntl_audio_report(); } catch (e_aud) { ntl_log("aud", "[aud] ntl_audio_report exception: " + string(e_aud)); }
        }
    }
}

// Neutraled map navigation: player movement + camera + object interaction
if (variable_global_exists("ntl_player") && variable_global_exists("ntl_test_map"))
{
    try { ntl_player_step(global.ntl_test_map); } catch (e) { ntl_log("player", "[ntl] events/Step_1.gml:236 ntl_player_step caught: " + string(e)); }
    try { ntl_player_interact(global.ntl_test_map); } catch (e) { ntl_log("player", "[ntl] events/Step_1.gml:237 ntl_player_interact caught: " + string(e)); }
}

// Update Kristal object instances
if (variable_global_exists("ntl_objects"))
{
    try { ntl_obj_step(); } catch (e) { ntl_log("obj", "[ntl] events/Step_1.gml:243 ntl_obj_step caught: " + string(e)); }
}

// Kristal mod per-frame callbacks
ntl_kristal_frame();

// Main loop takeover (a mod can fully control every frame)
try { ntl_loop_emit("step"); } catch (e) { ntl_log("loop", "[ntl] events/Step_1.gml:250 ntl_loop_emit(step) caught: " + string(e)); }

// Frame event broadcast
ntl_emit("on_frame", [global.ntl_frames]);
ntl_live_emit("on_frame", global.ntl_frames);
