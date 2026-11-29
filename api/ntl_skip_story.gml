/// ntl_skip_story(op, [maxFrames]) -- the "skip story" engine (shared by the player and the agent)
/// op = "start" | "stop" | "status" | "tick"
///
/// ★ Division of labour vs. the vanilla "hold C / Ctrl to fast-forward" (the user has confirmed that is a vanilla feature, so we do not rebuild it):
///   Vanilla fast-forward = speed up the typewriter animation + auto-repeat Z/X, but **each line still waits for the player to advance** (automash_timer loop),
///   see dump/ch1/objects/obj_writer.gml:194-212 -- the condition is global.flag[10] == 1 || scr_debug(),
///   the key binding button3_h() reads global.input_held[6]/[9], i.e. C or Ctrl (scr_controls_default.gml:54-57).
///   This engine = **skip the whole segment**: it presses Z for the player automatically and stops only when "the story stops changing", so one keypress runs a whole cutscene.
///
/// ★ Why the inject point is global.input_pressed[4] / held[4]:
///   obj_time's Step_1 (depth -9999) rebuilds the three input_pressed/held tables with keyboard_check first on every frame;
///   obj_ntl_core's Step_1 (depth 0, the caller of this function) runs later, so values written there are, in the same frame,
///   visible to every object that runs afterwards -- including obj_writer, which reads button1_p() inside Draw_*.
///   (This is also the path ntl_agent_btn_tick already uses and that has been proven effective on real hardware.)
///
/// ★ Stop conditions (four of them):
///   1) Within 300 consecutive frames (5 seconds) "room / plot / number of dialogue objects / current dialogue text length / total global instance count" all stay unchanged,
///      and **no obj_writer is currently in an "advanceable" state** => the story has really stopped
///      (2026-11-17 real-hardware lesson: looking only at the fingerprint misjudges "dialogue waiting for the player to press Z" as unchanged and stops too early;
///        now a writer that is typing halt==0 or waiting to advance halt==1/2 always counts as "still in the story")
///   2) Hitting an embedded choice (obj_writer.halt == 5, choicer #4/#5 triggered by \\C1/\\C2) stops it at once
///      -- choices change the story branch, so we must not blind-pick for the player
///   3) The maximum frame count is reached (1800 frames = 30 seconds by default, overridable via the argument, hard cap 36000)
///   4) A manual skipstory off
var _op = string_lower(string_trim(string(argument[0])));
if (!variable_global_exists("ntl_skip_on"))
{
    global.ntl_skip_on = 0;
    global.ntl_skip_next = 0;
    global.ntl_skip_until = 0;
    global.ntl_skip_still = 0;
    global.ntl_skip_sig = "";
    global.ntl_skip_presses = 0;
    global.ntl_skip_reason = "";
    global.ntl_skip_release = 0;
}

if (_op == "start")
{
    var _maxf = 1800;
    if (argument_count > 1)
    {
        var _mv = real(argument[1]);
        if (is_real(_mv) && _mv > 0) _maxf = min(36000, floor(_mv));
    }
    var _fr = 0;
    if (variable_global_exists("ntl_frames")) _fr = global.ntl_frames;
    else if (variable_global_exists("ntl_agent_frame")) _fr = global.ntl_agent_frame;
    global.ntl_skip_on = 1;
    global.ntl_skip_next = _fr + 2;
    global.ntl_skip_until = _fr + _maxf;
    global.ntl_skip_still = 0;
    global.ntl_skip_sig = "";
    global.ntl_skip_presses = 0;
    global.ntl_skip_reason = "";
    return 1;
}
if (_op == "stop")
{
    global.ntl_skip_on = 0;
    // Always release the virtual key when stopping: otherwise this fake "Z is held" state stays in the guard forever
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_release = 0;
    if (global.ntl_skip_reason == "") global.ntl_skip_reason = "stopped by user";
    return 0;
}
if (_op == "status") return global.ntl_skip_on;

// ---------- tick: driven every frame (called by ntl_console_power_tick in obj_ntl_core's Step) ----------
if (!variable_global_exists("ntl_skip_tick_calls")) global.ntl_skip_tick_calls = 0;
global.ntl_skip_tick_calls += 1;
if (global.ntl_skip_on != 1) return 0;

var _f = 0;
if (variable_global_exists("ntl_frames")) _f = global.ntl_frames;
else if (variable_global_exists("ntl_agent_frame")) _f = global.ntl_agent_frame;
// Diagnostics: dump the tick state once every 60 frames to locate problems such as "the command took effect but the story did not advance"
if ((_f % 60) == 0)
{
    ntl_log("skip", "tick f=" + string(_f) + " next=" + string(global.ntl_skip_next) + " until=" + string(global.ntl_skip_until)
        + " presses=" + string(global.ntl_skip_presses) + " still=" + string(global.ntl_skip_still)
        + " writer=" + string(instance_number(obj_writer)));
}
// The frame cap goes first: it has nothing to do with the story fingerprint and must be tested first at all times
if (_f >= global.ntl_skip_until)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "reached max frames";
    ntl_console_log(ntl_ts("skip.done_time", [string(global.ntl_skip_presses)]));
    return 0;
}

// State fingerprint: room number / plot point / number of dialogue objects / length of the current dialogue's first line / total global instance count
// (2026-11-17 real-hardware lesson #2: krisroom con 12->20 has a cutscene with "no obj_writer but the story is advancing",
//   where the first four items all stay unchanged, which after 3 seconds is misjudged as stopped; the instance total catches the objects added/removed in that segment)
var _sig = string(room) + "|" + string(global.plot) + "|" + string(instance_number(obj_writer));
if (variable_global_exists("msg") && is_array(global.msg))
{
    if (array_length(global.msg) > 0) _sig += "|" + string(string_length(string(global.msg[0])));
}
// Note: do not use instance_count() (this run time throws and the outer catch swallows it, which kills the whole tick)
if (variable_global_exists("msgno")) _sig += "|" + string(global.msgno);

// ★ Activity test (2026-11-17 real-hardware correction): when a dialogue object is itself "waiting to be advanced", it counts as active even if the fingerprint does not change.
//   halt == 0  typing / typing interrupted; pressing Z here flushes this text to the end
//   halt == 1  waiting for the player to press Z for the next line; halt == 2 waiting for the player to press X to close the current box
//   halt == 5  embedded choice (\\C1 / \\C2 -> choicer #4/#5): never blind-press, just stop
var _busy = 0;
var _opt = 0;
if (instance_exists(obj_writer))
{
    var _w = instance_find(obj_writer, 0);
    var _wh = _w.halt;
    if (_wh == 0 || _wh == 1 || _wh == 2) _busy = 1;
    else if (_wh == 5) _opt = 1;
}
if (_sig != global.ntl_skip_sig)
{
    global.ntl_skip_sig = _sig;
    global.ntl_skip_still = 0;
}
else if (_busy == 1) global.ntl_skip_still = 0;
else global.ntl_skip_still += 1;

if (_opt == 1)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "encountered inline choice";
    ntl_console_log(ntl_ts("skip.done_opt", [string(global.ntl_skip_presses)]));
    return 0;
}

if (global.ntl_skip_still > 300)
{
    global.ntl_skip_on = 0;
    if (variable_global_exists("ntl_vk_down")) ds_map_replace(global.ntl_vk_down, "90", 0);
    global.ntl_skip_reason = "no change for 5 seconds";
    ntl_console_log(ntl_ts("skip.done_idle", [string(global.ntl_skip_presses)]));
    return 0;
}
// ★ Use both inject routes (2026-11-17 real-hardware lesson):
//   1) Virtual-key layer (ntl_vk_down/press): with the agent on, ntl_kb_guard_* checks it first,
//      and obj_time builds input_held[4] / input_pressed[4] by itself through keyboard_check
//      -- this is the only route proven 100% effective from a lower object (input tap enter uses it).
//   2) Writing global.input_pressed[4]/held[4] directly: works when we run after obj_time and the object order is favourable,
//      and it is the only route when the agent is off (the player types skipstory themselves).
if (_f >= global.ntl_skip_next)
{
    if (!variable_global_exists("ntl_vk_down"))
    {
        global.ntl_vk_down = ds_map_create();
        global.ntl_vk_press = ds_map_create();
        global.ntl_vk_release = ds_map_create();
        global.ntl_vk_autoup = ds_map_create();
    }
    ds_map_replace(global.ntl_vk_down, "90", 1);
    ds_map_replace(global.ntl_vk_press, "90", _f);
    global.ntl_skip_release = _f + 5;
    global.input_pressed[4] = 1;
    global.input_held[4] = 1;
    global.ntl_skip_next = _f + 12;
    global.ntl_skip_presses += 1;
}
// Release the key ourselves: ntl_agent_autoup_tick only runs with the agent on, and nobody releases keys for us on the player side
if (global.ntl_skip_release > 0 && _f >= global.ntl_skip_release)
{
    ds_map_replace(global.ntl_vk_down, "90", 0);
    ds_map_replace(global.ntl_vk_release, "90", _f);
    global.ntl_skip_release = 0;
}
return 0;
