/// ntl_agent_cmd(line) -- execute one agent command and return the new console text (possibly multiple lines)
/// Dispatch strategy: agent-specific commands (state/input/agent) are consumed first, everything else is forwarded to ntl_console_exec
/// -- this way the agent naturally gets all 64 built-in commands plus every mod-registered command.
var _line = string_trim(string(argument[0]));
if (_line == "") return "";

if (_line == "state" || _line == "snapshot")
{
    // Note: state generation reads arbitrary globals and a type surprise (array to real) throws immediately -- it must be caught here,
    // otherwise the whole batch of commands in ntl_agent_consume is aborted (visible as no record of this seq at all in the outbox).
    var _ok = 0;
    try { _ok = ntl_agent_write_state(); }
    catch (e_state) { return "[agent] Failed to build status: " + string(e_state); }
    return (_ok == 1) ? "[agent] Status written to state.json" : "[agent] Failed to write status (directory not writable?)";
}
if (_line == "agent off")
{
    global.ntl_agent_on = 0;
    global.ntl_agent_exclusive = 0;
    return "[agent] Disabled (mode.flag still exists; it will be reopened next round. Delete mode.flag to disable permanently)";
}
if (string_copy(_line, 1, 6) == "input ") return ntl_agent_input(string_delete(_line, 1, 6));

// btn press|hold|release|tap <index> [frames]: write the vanilla input abstraction layer directly (global.input_pressed/held/released)
// This is the only 100% reliable vanilla input injection point: obj_time scans the keyboard each frame and fills these three tables, and every button1_p/button2_h/button3_p reads them
if (string_copy(_line, 1, 4) == "btn ")
{
    var _ba = ntl_live_split_args(string_delete(_line, 1, 4));
    if (array_length(_ba) < 2) return "[btn] Usage: btn press|hold|release|tap <index> [frames] (index: button1=4/7, button2=5/8, button3=6/9)";
    var _bop = string_lower(string(_ba[0]));
    var _bix = real(string(_ba[1]));
    if (array_length(_ba) >= 3) return ntl_agent_btn(_bop, _bix, real(string(_ba[2])));
    return ntl_agent_btn(_bop, _bix);
}

// probe <key name>: diagnostics -- lists the four states of virtual and real keys at once, to tell whether the injection is actually seen by the game
if (string_copy(_line, 1, 5) == "probe")
{
    var _arg = string_trim(string_delete(_line, 1, 5));
    if (_arg == "") _arg = "z";
    var _vk = ntl_agent_vk(_arg);
    if (_vk < 0) return "[probe] Unknown key: " + _arg;
    var _po = "[probe] " + _arg + " vk=" + string(_vk);
    _po += " virt_down=" + string(ntl_agent_vk_down(_vk));
    _po += " virt_press=" + string(ntl_agent_vk_pressed(_vk));
    _po += " real_down=" + string(keyboard_check(_vk));
    _po += " real_press=" + string(keyboard_check_pressed(_vk));
    _po += " frame=" + string(global.ntl_agent_frame);
    _po += " guard_calls=" + string(variable_global_exists("ntl_guard_calls") ? global.ntl_guard_calls : -1);
    _po += " guard_hits=" + string(variable_global_exists("ntl_guard_hits") ? global.ntl_guard_hits : -1);
    _po += " adv_n=" + string(variable_global_exists("ntl_agent_adv_n") ? global.ntl_agent_adv_n : -1);
    _po += " adv_ticks=" + string(variable_global_exists("ntl_agent_adv_ticks") ? global.ntl_agent_adv_ticks : -1);
    _po += " adv_next=" + string(variable_global_exists("ntl_agent_adv_next") ? global.ntl_agent_adv_next : -1);
    _po += " agent_on=" + string(variable_global_exists("ntl_agent_on") ? global.ntl_agent_on : -1);
    return _po;
}

// shot <name>: have the game take a screenshot itself (saved to program_directory/Neutraled/shots/); the agent side can read the image directly
if (string_copy(_line, 1, 4) == "shot")
{
    var _sn = string_trim(string_delete(_line, 1, 4));
    if (_sn == "") _sn = "agent-" + string(global.ntl_agent_frame);
    try { ntl_screenshot(_sn); }
    catch (e_shot) { return "[shot] Screenshot exception: " + string(e_shot); }
    return "[shot] " + _sn;
}

// skip: vanilla plot fast-forward -- the vanilla key is button2 (hold X/Shift), but it requires ALREADY=1 (second playthrough)
// and SKIPBUFFER<0 (decremented by 1 each frame). Here both preconditions are flattened away so button2 hold takes effect immediately.
// skip: skip the plot (not fast-forward). Fast-forward is vanilla's own: holding C/Ctrl (with flag[10]==1 obj_writer
// auto-fires Z+X to speed up typing, see dump/ch1/objects/obj_writer.gml:194-212). The skip here presses
// Z for the player all the way, stopping only after a full 3 seconds with no change in the cutscene -- see api/ntl_skip_story.gml.
if (_line == "skip" || string_copy(_line, 1, 5) == "skip ")
{
    var _ss = string_trim(string_delete(_line, 1, 5));
    if (string_lower(_ss) == "off" || _ss == "0")
    {
        ntl_skip_story("stop");
        return "[skip] Stopped";
    }
    var _sm = 1800;
    if (_ss != "")
    {
        var _sv = real(_ss);
        if (is_real(_sv) && _sv > 0) _sm = min(36000, floor(_sv));
    }
    ntl_skip_story("start", _sm);
    return "[skip] Start skipping story (max " + string(_sm) + " frames; auto-stops after 3 s without change; skip off stops it manually)";
}

// fastfwd: push alarm[4] of every current instance's event timer down to 1 frame (state machines such as DEVICE_CONTACT advance on it)
if (_line == "fastfwd")
{
    var _na = 0;
    with (all)
    {
        for (var _ai = 0; _ai < 12; _ai += 1)
        {
            if (alarm[_ai] > 1) { alarm[_ai] = 1; _na += 1; }
        }
    }
    return "[fastfwd] Compressed " + string(_na) + " alarms (all instances 0..11)";
}

// fastfwd on|off: compress alarms automatically every frame (continuous fast-forward until turned off)
if (string_copy(_line, 1, 8) == "fastfwd ")
{
    var _fa = string_lower(string_trim(string_delete(_line, 1, 8)));
    global.ntl_ff_auto = (_fa == "on") ? 1 : 0;
    return "[fastfwd] Auto-compressing alarm each frame = " + string(global.ntl_ff_auto);
}

// walk <x> <y> [max frames]: walk to the target coordinates (one command covers the whole trip; no external per-frame loop)
if (string_copy(_line, 1, 5) == "walk ") return ntl_agent_walk(string_delete(_line, 1, 5));
if (_line == "walk") return ntl_agent_walk("status");

// instances: write every instance of the current room to instances.json (for the P4 room inspection)
if (_line == "instances") return ntl_agent_instances();

// battleinfo: dump the real properties of the enemy slots in the current battle (the on-device acceptance criterion for the MER fix)
if (_line == "battleinfo") return ntl_agent_battle();

// rooms: enumerate every room in data.win and write rooms.json (the first step of the P4 full inspection)
if (_line == "rooms") return ntl_agent_rooms();

// tp <x> <y>: teleport the player (obj_mainchara) to the given coordinates (used by P4 to trigger interactions: tp next to the target, then tap z)
if (string_copy(_line, 1, 3) == "tp ")
{
    var _targs = ntl_live_split_args(string_delete(_line, 1, 3));
    if (array_length(_targs) < 2) return "[tp] Usage: tp <x> <y>";
    var _poi = asset_get_index("obj_mainchara");
    if (_poi < 0) return "[tp] obj_mainchara not found";
    var _pinst2 = instance_find(_poi, 0);
    if (_pinst2 == noone) return "[tp] Player instance does not exist (no obj_mainchara in current room)";
    var _tx = real(_targs[0]);
    var _ty = real(_targs[1]);
    with (_pinst2) { x = _tx; y = _ty; }
    return "[tp] player -> (" + string(_tx) + ", " + string(_ty) + ")";
}

if (!variable_global_exists("ntl_console_lines")) global.ntl_console_lines = ds_list_create();
var _before = ds_list_size(global.ntl_console_lines);
try { ntl_console_exec(_line); }
catch (e_cmd) { return "[agent] Execution exception: " + string(e_cmd); }
var _after = ds_list_size(global.ntl_console_lines);
var _out = "";
for (var _i = _before; _i < _after; _i += 1)
{
    if (_i > _before) _out += chr(10);
    _out += string(ds_list_find_value(global.ntl_console_lines, _i));
}
return _out;
