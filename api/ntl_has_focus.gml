/// ntl_has_focus() -- is the game window in the foreground (the master gate for all our keyboard_check_direct reads)
/// background: DELTARUNE may call keyboard_clear_all() every frame, so all our input uses keyboard_check_direct
///   (hardware state, which GM state clearing cannot wipe); but hardware state **does not know about windows** -- while the game is in the background, the player typing
///   in another window would also be read by us (user measured: the console captured input typed outside the game).
/// decision order: os_is_paused() (the game's own obj_time uses it to detect "switched away") → window_has_focus() (only on newer run times)
///   → if neither is available return 1 (keep the old behaviour, never break normal input).
/// evaluated once per frame (cached in global.ntl_focus_now / ntl_focus_frame), and one log line is written whenever the state flips, for evidence.
if (variable_global_exists("ntl_focus_frame") && variable_global_exists("ntl_focus_now")
    && global.ntl_focus_frame == global.ntl_frames)
{
    return global.ntl_focus_now;
}
// ★ development/automation escape hatch (2026-10-31, used by C5): when <game root>\Neutraled\input-no-focus.flag exists,
//   treat the window as focused. Reason: on this machine GameInputSvc holds the foreground permanently, and neither win32 SetForegroundWindow/
//   SwitchToThisWindow can grab it (measured on device), while headless automation still injects keys and needs the key reading logic to let them through.
//   do not create this file for normal play (it lets background keys leak into the game, which is exactly what this function prevents).
if (file_exists(program_directory + "Neutraled/input-no-focus.flag"))
{
    global.ntl_focus_now = 1;
    global.ntl_focus_frame = global.ntl_frames;
    return 1;
}
var _f = 1;
var _paused = -1;
try { _paused = os_is_paused(); } catch (e) { _paused = -1; }
if (_paused == 1) _f = 0;
if (_f == 1)
{
    // window_has_focus() does not exist on some run times -- calling it throws, which is swallowed here (degrading to the check above)
    try { if (!window_has_focus()) _f = 0; } catch (e2) { }
}
global.ntl_focus_now = _f;
global.ntl_focus_frame = global.ntl_frames;
if (!variable_global_exists("ntl_focus_last") || global.ntl_focus_last != _f)
{
    if (variable_global_exists("ntl_focus_last"))
    {
        ntl_log("focus", "[focus] Window focus state → " + string(_f) + " (os_is_paused=" + string(_paused) + ")");
        if (_f == 1) ntl_key_reset();   // back in the foreground: clear the state from the unfocused period, do not treat "the key held back then" as a fresh press
    }
    global.ntl_focus_last = _f;
}
return _f;
