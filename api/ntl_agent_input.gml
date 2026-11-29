/// ntl_agent_input(sub) -- perform virtual key injection: down|up|tap <key>
/// Returns one human-readable line of result (goes into outbox).
var _s = string_trim(string(argument[0]));
if (_s == "") return "[input] subcommand required: down|up|tap <key>";
var _args = ntl_live_split_args(_s);
if (string_lower(string(_args[0])) == "stop")
{
    if (variable_global_exists("ntl_vk_rep_vk")) global.ntl_vk_rep_vk = -1;
    return "[input] auto-repeat stopped";
}
if (array_length(_args) < 2) return "[input] usage: down|up|tap|repeat <key> [Frames]";
var _op = string_lower(string(_args[0]));
var _vk = ntl_agent_vk(_args[1]);
if (_vk < 0) return "[input] unknown key: " + string(_args[1]);

if (!variable_global_exists("ntl_vk_down")) global.ntl_vk_down = ds_map_create();
if (!variable_global_exists("ntl_vk_press")) global.ntl_vk_press = ds_map_create();
if (!variable_global_exists("ntl_vk_release")) global.ntl_vk_release = ds_map_create();
if (!variable_global_exists("ntl_vk_autoup")) global.ntl_vk_autoup = ds_map_create();

var _k = string(_vk);
var _f = global.ntl_agent_frame;

if (_op == "down" || _op == "press" || _op == "hold")
{
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    // hold with a frame count = hold for N frames then auto-release (hold used to fall into the down branch without scheduling autoup, so it never released)
    if (_op == "hold" && array_length(_args) >= 3)
    {
        var _hn = max(2, floor(real(string(_args[2]))));
        ds_map_replace(global.ntl_vk_autoup, _k, _f + _hn);
        return "[input] hold " + string(_args[1]) + " (vk " + _k + ", held for " + string(_hn) + " frames)";
    }
    return "[input] down " + string(_args[1]) + " (vk " + _k + ")";
}
if (_op == "up" || _op == "release")
{
    ds_map_replace(global.ntl_vk_down, _k, 0);
    ds_map_replace(global.ntl_vk_release, _k, _f);
    return "[input] up " + string(_args[1]) + " (vk " + _k + ")";
}
if (_op == "advance")
{
    // tap once automatically every period frames, n times in total. Used to fast-forward dialogue (5-10x faster than tapping one by one).
    var _n2 = 30;
    if (array_length(_args) >= 3) _n2 = max(1, floor(real(string(_args[2]))));
    var _per = 20;
    if (array_length(_args) >= 4) _per = max(6, floor(real(string(_args[3]))));
    global.ntl_agent_adv_vk = _vk;
    global.ntl_agent_adv_n = _n2;
    global.ntl_agent_adv_period = _per;
    global.ntl_agent_adv_next = _f + 2;
    global.ntl_agent_adv_ticks = 0;
    return "[input] advance " + string(_args[1]) + " x" + string(_n2) + " (period " + string(_per) + " frames)";
}
if (_op == "repeat")
{
    // Auto-repeat: keep producing "press->release" edges with the hold frames as the period, until it stops itself after _n frames.
    // Used to fast-forward dialogue (a single tap often loses its edge to the object execution order; measured: 6 taps only advanced one line).
    var _n = 120;
    if (array_length(_args) >= 3) _n = max(8, floor(real(string(_args[2]))));
    var _gap = 12;
    if (array_length(_args) >= 4) _gap = max(2, floor(real(string(_args[3]))));
    global.ntl_vk_rep_vk = _vk;
    global.ntl_vk_rep_until = _f + _n;
    global.ntl_vk_rep_hold = 4;
    global.ntl_vk_rep_gap = _gap;
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    ds_map_replace(global.ntl_vk_autoup, _k, _f + 4);
    return "[input] repeat " + string(_args[1]) + " (vk " + _k + ", " + string(_n) + " frames auto-repeat, period " + string(4 + _gap) + " frames)";
}
if (_op == "tap")
{
    // Hold duration: 8 frames by default (~133ms, close to a real person's tap). 2 frames is too short -- measured: the game does not
    // pick it up within 2 frames (dialogue/menus do not react at all), while 8 frames works reliably. Write "input tap z 20" to set the frame count yourself.
    var _hold = 8;
    if (array_length(_args) >= 3) _hold = max(2, floor(real(string(_args[2]))));
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    ds_map_replace(global.ntl_vk_autoup, _k, _f + _hold);
    return "[input] tap " + string(_args[1]) + " (vk " + _k + ", held for " + string(_hold) + " frames)";
}
return "[input] unknown subcommand: " + _op + " (available: down|up|tap)";
