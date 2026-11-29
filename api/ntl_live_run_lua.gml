/// ntl_live_run_lua(astNode, env, label) - execute a Lua AST (called by emit according to the file extension)
var _ast = argument[0];
var _label = (argument_count > 2) ? string(argument[2]) : "lua";

if (!variable_global_exists("ntl_lua_globals"))
{
    global.ntl_lua_globals = ntl_lua_table_new();
    ntl_lua_stdlib();
}
ntl_lua_stdlib2();   // Supplementary libraries: metatables / require / os, etc.
if (!variable_global_exists("ntl_love_registered"))
{
    ntl_love_init();      // LOVE2D API bridging
    ntl_kristal_init();   // Kristal engine compatibility layer
    try { ntl_kristal_world_init(); } catch (e) { ntl_log("live", "[ntl] ntl_live_run_lua.gml:15 ntl_kristal_world_init failed: " + string(e)); }     // Game.world mapping
    try { ntl_kristal_battle_init(); } catch (e) { ntl_log("live", "[ntl] ntl_live_run_lua.gml:16 ntl_kristal_battle_init failed: " + string(e)); }    // Battle/dialogue bridging
    try { ntl_mod_registry_init(); } catch (e) { ntl_log("live", "[ntl] ntl_live_run_lua.gml:17 ntl_mod_registry_init failed: " + string(e)); }      // Mod interop registry
    ntl_kristal_class_init();   // Kristal class system + base classes
    global.ntl_love_registered = 1;
}
if (!variable_global_exists("ntl_lua_env"))
{
    global.ntl_lua_env = ntl_lua_env_new(global.ntl_lua_globals);
}

global.ntl_lua_err = "";
// Error location: current script/mod (only ctx_module is changed for error reporting; ntl_current_mod is left alone)
if (!variable_global_exists("ntl_ctx_module") || string(global.ntl_ctx_module) == "")
    global.ntl_ctx_module = _label;
// Inject event arguments (frame number for on_frame / room number for on_room_load, etc.)
var _argVal = undefined;
if (argument_count > 3) _argVal = argument[3];
if (_argVal != undefined)
{
    ntl_lua_env_declare(global.ntl_lua_env, "arg", _argVal);
    ntl_lua_env_declare(global.ntl_lua_env, "event_arg", _argVal);
}
if (variable_global_exists("ntl_lua_mod_dir"))
    ntl_lua_env_declare(global.ntl_lua_env, "__mod_dir", global.ntl_lua_mod_dir);

var _body = ds_map_find_value(_ast, "ast");
if (!is_array(_body)) { ntl_log("lua", "[run_lua] AST is not a statement array!"); return false; }

// ★★★ Mod crash isolation: the whole Lua execution is wrapped in try/catch
//     otherwise any GML-level exception (such as an interpreter internal error) would crash the whole game outright
try
{
    ntl_lua_ev_block(global.ntl_lua_env, _body);
}
catch (_e)
{
    ntl_log("lua", "[" + _label + "] **Interpreter exception isolated** (game continues running)");
    ntl_log("lua", "        Error: " + string(_e));
    ntl_log("lua", "        Context: " + (variable_global_exists("ntl_ctx_module") ? string(global.ntl_ctx_module) : "?") +
                    " / " + (variable_global_exists("ntl_ctx_event") ? string(global.ntl_ctx_event) : "?"));
    ntl_log("lua", "        Suggestion: check recent changes to this script; run reload in the console to reload");
    global.ntl_lua_err = "";
    return false;
}

if (global.ntl_lua_err != "")
{
    ntl_log("lua", "[" + _label + "] Runtime error: " + global.ntl_lua_err);
    global.ntl_lua_err = "";
    return false;
}
return true;
