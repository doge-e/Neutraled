/// ntl_skip_intro() -- skip a chapter's opening sequence per config (legend / DELTARUNE title card)
/// All controlled by config.json switches, off by default (does not affect the normal experience).
///
/// ★ 2026-10-02 fix (user reported "after skipping the legend the music did not follow")
///   The old implementation only did room_goto(PLACE_MENU), dropping the whole **audio wind-down** of the official skip:
///     · end of obj_legend_Draw_0 (official skip): mus_volume(global.currentsong[1], 0, 15) fades the legend BGM out,
///       19 frames later snd_free(global.currentsong[0]) frees the audio stream and global.flag[6] = 0; 20 frames later room_goto(137 = PLACE_LOGO);
///     · end of PROCESS_LOGO_Draw_0 (official skip): snd_volume(NOISE, 0, 20) fades the title-card sound out, then room_goto(139 = PLACE_MENU).
///   The old implementation did neither => legend.ogg played all the way into the save screen (music out of step with the visuals) and flag[6] was left at 1.
///
/// ★ 2026-10-02 extra user request: "play the save-screen music directly, skip legend.ogg"
///   => the legend branch no longer waits 19/20 frames for the official fade sequence; it **stops legend.ogg on the spot** (and resets flag[6]),
///     and goes straight to PLACE_MENU (save screen) once the screen is blacked out -- there the official DEVICE_MENU starts AUDIO_STORY.ogg.
///     (when skip_logo is off, it still takes the official path to PLACE_LOGO for the title card.)
///   Save-screen music fallback: DEVICE_MENU's snd_init goes through global.ntl_stream_cache; if the holder in the cache was already
///   destroyed by snd_free_all, the old Injector had cached a **dead stream handle** => silent music. After skipping in, this waits ~1 second to confirm
///   currentsong[1] is not playing, then starts an AUDIO_STORY.ogg stream itself the official way (only once).
///   Uses only **core functions + lookup by name via asset_get_index**, not relying on same-named scripts (mus_volume / snd_free, etc.) that may not exist in every chapter.

if (!variable_global_exists("ntl_cfg")) return 0;
if (!is_real(global.ntl_cfg) || !ds_exists(global.ntl_cfg, ds_type_map)) return 0;
// Defensive: in a process where scr_ntl_init never ran these globals may not exist yet
if (!variable_global_exists("ntl_skip_room")) global.ntl_skip_room = -1;
if (!variable_global_exists("ntl_skip_frame")) global.ntl_skip_frame = 0;
if (!variable_global_exists("ntl_skip_phase")) global.ntl_skip_phase = 0;
if (!variable_global_exists("ntl_skip_log_room")) global.ntl_skip_log_room = -1;
if (!variable_global_exists("ntl_skip_menu_guard")) global.ntl_skip_menu_guard = 0;

var _skip_legend = ds_map_find_value(global.ntl_cfg, "skip_legend");
var _skip_logo = ds_map_find_value(global.ntl_cfg, "skip_logo");
// auto_skip_intro = the master switch for "skip both intros", no need to enable skip_legend / skip_logo separately
if (ds_map_find_value(global.ntl_cfg, "auto_skip_intro") == 1)
{
    _skip_legend = 1;
    _skip_logo = 1;
}
if (_skip_legend != 1 && _skip_logo != 1) return 0;

var _rn = "";
try { _rn = room_get_name(room); } catch (e_rn) { _rn = ""; }
if (string_length(_rn) == 0) return 0;

var _isLegend = (_rn == "room_legend" || _rn == "room_legend_neo");
var _isLogo = (_rn == "PLACE_LOGO");
var _isMenu = (_rn == "PLACE_MENU");

// ---------- save screen (PLACE_MENU): only a fallback watch for "is music playing", does not disturb the official device ----------
// The watch window is armed on a successful skip (see the two global.ntl_skip_menu_guard = 180 below); it stays 0 on a normal menu entry.
if (_isMenu)
{
    if (global.ntl_skip_menu_guard > 0)
    {
        global.ntl_skip_menu_guard -= 1;
        if (global.ntl_skip_menu_guard == 120)
        {
            var _playing = 0;
            if (variable_global_exists("currentsong"))
            {
                try { _playing = audio_is_playing(global.currentsong[1]); } catch (e_msq) { _playing = 0; }
            }
            if (_playing == 1)
            {
                ntl_log("skip", "Save screen audio OK: AUDIO_STORY is playing");
            }
            else
            {
                var _stream = -1;
                try { _stream = audio_create_stream("mus/AUDIO_STORY.ogg"); } catch (e_ms1) { _stream = -1; }
                if (_stream < 0)
                {
                    try { _stream = audio_create_stream(working_directory + "../mus/AUDIO_STORY.ogg"); } catch (e_ms2) { _stream = -1; }
                }
                if (_stream >= 0)
                {
                    var _inst = -1;
                    try { _inst = audio_play_sound(_stream, 90, 1); } catch (e_ms3) { _inst = -1; }
                    if (_inst >= 0)
                    {
                        try { audio_sound_gain(_inst, 0.95, 0); } catch (e_ms4) { }
                        if (variable_global_exists("currentsong"))
                        {
                            global.currentsong[0] = _stream;
                            global.currentsong[1] = _inst;
                        }
                        ntl_log("skip", "Save screen has no BGM: restored AUDIO_STORY.ogg the official way (stream=" + string(_stream) + " inst=" + string(_inst) + ")");
                    }
                    else
                    {
                        ntl_log("skip", "[Warning] Save screen has no BGM, and AUDIO_STORY stream playback failed");
                    }
                }
                else
                {
                    ntl_log("skip", "[Warning] Save screen has no BGM, and cannot open mus/AUDIO_STORY.ogg");
                }
            }
        }
    }
    return 0;
}

if (!_isLegend && !_isLogo)
{
    global.ntl_skip_frame = 0;
    global.ntl_skip_phase = 0;
    global.ntl_skip_log_room = -1;
    return 0;
}
if (_isLegend && _skip_legend != 1) return 0;
if (_isLogo && _skip_logo != 1) return 0;

// Reset session state on a room change
if (global.ntl_skip_room != room)
{
    global.ntl_skip_room = room;
    global.ntl_skip_frame = 0;
    global.ntl_skip_phase = 0;
    global.ntl_skip_log_room = -1;
}

// Official script convention: values are written for 30 fps; divide by fps_scale to convert to the actual frame rate
var _fs = 1;
if (variable_global_exists("fps_scale") && is_real(global.fps_scale) && global.fps_scale > 0) _fs = global.fps_scale;

// ---------- stage 0 -> 1: fade the screen out + **cut the playing intro audio on the spot** ----------
if (global.ntl_skip_phase == 0)
{
    global.ntl_skip_frame += 1;
    var _delay = ds_map_find_value(global.ntl_cfg, "intro_delay");
    if (!is_real(_delay) || _delay < 0) _delay = 45;      // Matches the defaults in ntl_config_load
    if (global.ntl_skip_frame < _delay) return 0;

    var _fadeIdx = asset_get_index("obj_fadeout");
    if (_fadeIdx >= 0)
    {
        var _fade = instance_create(0, 0, _fadeIdx);
        if (_isLegend) { _fade.fadespeed = 0.08; } else { _fade.fadespeed = 0.04 / _fs; }
    }

    var _faded = 0;
    if (_isLegend)
    {
        // ★ User request: do not let legend.ogg keep playing -- stop it outright (no official 15-frame fade), then enter the save screen playing AUDIO_STORY
        if (variable_global_exists("currentsong"))
        {
            try { audio_stop_sound(global.currentsong[1]); _faded = 1; }
            catch (e_lgstop) { ntl_log("skip", "[Warning] Failed to stop legend BGM: " + string(e_lgstop)); }
        }
        if (variable_global_exists("flag"))
        {
            try { global.flag[6] = 0; }
            catch (e_lgflag) { ntl_log("skip", "[Warning] Failed to reset flag[6]: " + string(e_lgflag)); }
        }
    }
    else
    {
        var _poIdx = asset_get_index("PROCESS_LOGO");
        if (_poIdx >= 0 && instance_exists(_poIdx))
        {
            var _po = instance_find(_poIdx, 0);
            if (_po != noone)
            {
                try { audio_sound_gain(_po.NOISE, 0, 667); _faded = 1; }
                catch (e_logofade) { ntl_log("skip", "[Warning] Failed to fade out the title-card sound: " + string(e_logofade)); }
                _po.skipped = 1;      // Take over explicitly so the official code does not trigger it a second time
                _po.skiptimer = 0;
            }
        }
    }
    global.ntl_skip_menu_guard = 180;      // After reaching the save screen, watch for 3 seconds: confirm music is playing, start it if not
    if (global.ntl_skip_log_room != room)
    {
        global.ntl_skip_log_room = room;
        if (_isLegend)
        {
            ntl_log("skip", "Skipped intro " + _rn + ": legend.ogg stopped on the spot, flag[6] reset (audio " + ((_faded == 1) ? "muted" : "object not found") + ")");
        }
        else
        {
            ntl_log("skip", "Skipped intro " + _rn + ": title-card sound fade-out " + ((_faded == 1) ? "done" : "not performed (no matching audio object)"));
        }
    }
    global.ntl_skip_phase = 1;
    global.ntl_skip_frame = 0;
    return 1;
}

// ---------- stage 1 -> 2: go to the target room once the black fade completes ----------
global.ntl_skip_frame += 1;

if (_isLegend)
{
    // 12 frames of black (~0.4 s) is enough; then go straight to the target room
    if (global.ntl_skip_frame >= round(12 * _fs))
    {
        var _tgt = asset_get_index("PLACE_LOGO");
        if (_skip_logo == 1) _tgt = asset_get_index("PLACE_MENU");      // ★ User request: skip the title card and head straight for the save screen
        if (_tgt < 0 || _tgt == room) _tgt = asset_get_index("PLACE_MENU");
        if (_tgt < 0 || _tgt == room) _tgt = asset_get_index("PLACE_NAMING_JIKKEN");
        if (_tgt < 0 || _tgt == room)
        {
            ntl_log("skip", "[Warning] Target room after the legend not found; skip did not complete");
            global.ntl_skip_phase = 0;
            global.ntl_skip_frame = 0;
            return 0;
        }
        global.ntl_skip_frame = 0;
        global.ntl_skip_phase = 0;
        global.ntl_skip_room = -1;
        ntl_log("skip", "Legend skipped -> " + string(_tgt));
        room_goto(_tgt);
    }
    return 1;
}

// ---------- title card (PLACE_LOGO): official waits (30 * TARGET_FPS) / 15 frames then room_goto(139 = PLACE_MENU) ----------
if (global.ntl_skip_frame >= round(24 * _fs))
{
    var _tgt2 = asset_get_index("PLACE_MENU");
    if (_tgt2 < 0 || _tgt2 == room) { _tgt2 = asset_get_index("PLACE_NAMING_JIKKEN"); }
    if (_tgt2 < 0 || _tgt2 == room)
    {
        ntl_log("skip", "[Warning] Target room after the title card not found; skip did not complete");
        global.ntl_skip_phase = 0;
        global.ntl_skip_frame = 0;
        return 0;
    }
    global.ntl_skip_frame = 0;
    global.ntl_skip_phase = 0;
    global.ntl_skip_room = -1;
    ntl_log("skip", "Title card skipped -> " + string(_tgt2));
    room_goto(_tgt2);
}
return 1;
