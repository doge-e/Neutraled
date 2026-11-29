/// ntl_console_register_mod(name, desc, handler, usage) —— register a mod console command
///
/// ★ Scope resolution rules (user requirement):
///   - **ntl built-in commands need no prefix**: just help / mods / eval
///   - **mod commands must carry a namespace prefix**: my.mod:heal
///   - at execution: **check built-ins first**, and only when not found look up the mod command by "modid:name"
///   - name collisions: commands of different mods do not affect each other (each lives in its own namespace)
///
/// Usage (a mod's main.lua):
///   ntl_console_register_mod("heal", "Restore full HP", "console/heal.lua", "heal [target]")
///
/// After that players can type in the console:
///   > my.mod:heal            (with the prefix)
///   > help my.mod:heal       (look up usage)
var _name = string(argument[0]);
var _desc = string(argument[1]);
var _handler = (argument_count > 2) ? string(argument[2]) : "";
var _usage = (argument_count > 3) ? string(argument[3]) : "";

// current mod id (set by ntl_live_emit)
var _mod = "";
if (variable_global_exists("ntl_current_mod")) _mod = string(global.ntl_current_mod);
if (_mod == "") _mod = "unknown";

var _full = _mod + ":" + _name;
if (!variable_global_exists("ntl_console_cmds")) global.ntl_console_cmds = ds_map_create();

var _rec = ds_map_create();
ds_map_add(_rec, "desc", _desc);
ds_map_add(_rec, "fn", -1);
ds_map_add(_rec, "usage", _usage);
ds_map_add(_rec, "cat", "mod");
ds_map_add(_rec, "scope", "mod");
ds_map_add(_rec, "mod", _mod);
ds_map_add(_rec, "handler", _handler);

if (ds_map_exists(global.ntl_console_cmds, _full)) ds_map_replace(global.ntl_console_cmds, _full, _rec);
else ds_map_add(global.ntl_console_cmds, _full, _rec);

ntl_log("console", "[Command] " + _full + " registered (mod " + _mod + ")");
return 1;
