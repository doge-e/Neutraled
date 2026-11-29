/// ntl_console_capture(on) -- console input blocking (switched to the game's own kbdBlocked mechanism)
///
/// Key discovery: DELTARUNE has its own input blocking switch:
///   function sunkus_kb_block() { global.kbdBlocked = true; }
///   function sunkus_kb_check(arg0) { return global.kbdBlocked ? false : keyboard_check(arg0); }
/// So we only need to set global.kbdBlocked = true in BeginStep and the whole game's input is intercepted.
/// This function is kept as a compatibility entry point (it no longer remaps keys).
var _on = argument[0];
if (_on)
{
    global.kbdBlocked = true;
}
else
{
    global.kbdBlocked = false;
    // Restore the keyboard mapping (if anything was left over before)
    if (variable_global_exists("ntl_captured_keys"))
    {
        var _m = array_length(global.ntl_captured_keys);
        for (var _j = 0; _j < _m; _j += 1)
        {
            var _k2 = global.ntl_captured_keys[_j];
            if (_k2 > 0) keyboard_set_map(_k2, _k2);
        }
        global.ntl_captured_keys = [];
    }
}
return 0;
