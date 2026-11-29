/// ntl_ui_sfx(kind) -- the chapter selector's **own** UI sound effects (move / confirm)
/// kind: "move" (up/down movement, left/right paging) | "confirm" (the cue when a chapter **failed to launch**)
/// ★ 2026-10-03: a successful chapter launch **no longer plays confirm** (user-reported "the sound after selecting a chapter should be silenced"),
///   now confirm only sounds on paths that did not really launch, such as "this chapter has no content" (api/ntl_root_launch.gml).
///
/// ★ Why we must play it ourselves (2026-10-03 user report "after entering a normal chapter (including official ones) the move sound is gone on return"):
///   the move sound formerly heard in the selector came from the **official start screen obj_screen_start**
///   (--dumpall evidence: gml_Object_obj_screen_start_Step_0.gml:33/:39 -> audio_play_sound(7, 50, 0)).
///   while the official obj_CHAPTER_SELECT only goes through create_start_screen() on returning_0 (a fresh launch);
///   returning from a chapter carries returning_1 in the launch parameters => gml_Object_obj_CHAPTER_SELECT_Create_0.gml:61-64
///   goes straight to _current_state = Value_4 -> create_select_screen(), and that select screen is on our disable list
///   => after returning, the official side plays no sound at all (same for the external chapter park round trip).
///   Solution: the selector makes the sound itself, no longer depending on whether the official object is present; obj_screen_start is also added to the disable list
///   (see _takeMine in api/ntl_root_step.gml), avoiding two sources sounding at once (double sound).
///
/// Sound index: name first (still hits even if the asset table changed), falling back to the official index (7 = move, 6 = confirm);
///   when neither is available (audio_exists fails) it returns 0 silently, and a sound problem must never affect navigation.

if (!variable_global_exists("ntl_sfx_move"))
{
    var _mv = asset_get_index("snd_menumove");
    if (_mv < 0 || !audio_exists(_mv)) _mv = 7;
    var _cf = asset_get_index("snd_menuselect");
    if (_cf < 0 || !audio_exists(_cf)) _cf = 6;
    global.ntl_sfx_move = _mv;
    global.ntl_sfx_confirm = _cf;
    ntl_log("root", "[sfx] selector sfx indices: move=" + string(_mv) + " confirm=" + string(_cf));
}

var _kind = (argument_count > 0) ? string(argument[0]) : "move";
var _idx = (_kind == "confirm") ? global.ntl_sfx_confirm : global.ntl_sfx_move;
if (_idx < 0 || !audio_exists(_idx)) return 0;
try { audio_play_sound(_idx, 50, 0); }
catch (e_sfx) { ntl_log("root", "[sfx] Playback failed: " + string(e_sfx)); }
return 1;
