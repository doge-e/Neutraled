/// ntl_key_fire(key[, firstDelayUs, repeatUs]) -- "should this fire once this frame" (own press edge + hold auto-repeat)
/// Why not keyboard_check_pressed: DELTARUNE calls keyboard_clear_all() every frame, wiping GM's key state,
///   which shows up as "pressed but nothing happened" (user report: console Backspace often does not delete).
/// Why not raw keyboard_check_direct: it is hardware state and **is equally true when the game is not focused** --
///   typing in another window gets read in (measured by the user). So everything passes through the ntl_has_focus() gate.
/// Params: firstDelayUs = how long to hold before repeating starts (microseconds; 0 = fire only on the press edge)
///       repeatUs     = repeat interval (microseconds; <= 0 = no repeat)
/// Returns: 0 or 1 (trigger count this frame)
if (!variable_global_exists("ntl_key_state")) global.ntl_key_state = ds_map_create();
var _k = argument[0];
var _delay = (argument_count > 1) ? argument[1] : 0;
var _rate = (argument_count > 2) ? argument[2] : 0;
var _ks = string(_k);
// ★ Virtual key layer (agent input * and skipstory): Neutraled's own UI such as the root chapter selector reads keys through this script,
//   and keyboard_check_direct here is a **call inside a script**; the Injector's function redirection only applies to object event code,
//   so ntl_kb_guard_direct's injection does not reach it (measured: ntl_key_fire always 0). It checks the virtual key table here instead,
//   so the root selector can also be driven fully by an agent (fixed 2026-11-17; see docs/AGENT_PROTOCOL.md section 8 item 11).
var _virt = 0;
if (!(variable_global_exists("ntl_console_open") && global.ntl_console_open))
{
    if (variable_global_exists("ntl_vk_down") && ntl_agent_vk_down(_k)) _virt = 1;
}
var _now = ((ntl_has_focus() && keyboard_check_direct(_k)) || _virt) ? 1 : 0;
var _held = 0;
var _t = 0;
if (ds_map_exists(global.ntl_key_state, _ks))
{
    var _st = ds_map_find_value(global.ntl_key_state, _ks);
    _held = _st[0];
    _t = _st[1];
}
var _fire = 0;
if (_now == 1)
{
    if (_held == 0) { _fire = 1; _t = _delay; }
    else if (_rate > 0)
    {
        _t -= delta_time;                 // delta_time is in microseconds -> frame-rate independent
        if (_t <= 0) { _fire = 1; _t = _rate; }
    }
}
else _t = 0;
if (ds_map_exists(global.ntl_key_state, _ks)) ds_map_replace(global.ntl_key_state, _ks, [_now, _t]);
else ds_map_add(global.ntl_key_state, _ks, [_now, _t]);
return _fire;
