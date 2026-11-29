/// ntl_loop_emit(phase) -- call the attached mod scripts for each stage of the main loop
/// Returns 1 = a mod has taken over (the caller should skip the default behaviour)
var _phase = string(argument[0]);
if (!variable_global_exists("ntl_loop_hooks")) return 0;
if (!ds_map_exists(global.ntl_loop_hooks, _phase)) return 0;

var _h = ds_map_find_value(global.ntl_loop_hooks, _phase);
if (_h == "" || _h == undefined) return 0;

// Supports several comma-separated handlers (in registration order)
var _parts = string_split(_h, ",");
for (var _i = 0; _i < array_length(_parts); _i += 1)
{
    var _path = string_trim(_parts[_i]);
    if (_path == "") continue;
    global.ntl_lua_err = "";
    try
    {
        // ★ 2026-11-04 fix: the argument order used to be (src, path) (the signature is path, src, cache),
        //   so cache=undefined -> ntl_live_compile.gml:7 ds_map_exists(undefined) is a straight Code Error,
        //   which means the loop hook **never ran at all** (the error was caught as "[exception isolated]").
        //   Also, it used to test for syntax errors with ds_map_find_value(_ast,"ok") -- a Lua compile result has no "ok" key,
        //   so even a successful compile continued. It now always goes through ntl_lua_fastpath (caches the AST by path+mtime,
        //   so a per-frame hook no longer re-reads/re-parses from disk) and dispatches Lua/NTL execution accordingly.
        var _fp = ntl_lua_fastpath(_path);
        if (_fp == undefined) continue;
        var _ast = ds_map_find_value(_fp, "ast");
        global.ntl_last_was_lua = ds_map_find_value(_fp, "lua");
        var _env2 = undefined;
        if (global.ntl_last_was_lua == 1)
        {
            if (!variable_global_exists("ntl_lua_globals")) { global.ntl_lua_globals = ntl_lua_table_new(); ntl_lua_stdlib(); }
            if (!variable_global_exists("ntl_lua_env")) global.ntl_lua_env = ntl_lua_env_new(global.ntl_lua_globals);
            _env2 = global.ntl_lua_env;
            ntl_lua_env_declare(_env2, "phase", _phase);
        }
        else
        {
            _env2 = ntl_e_new_env();
            ntl_e_env_set(_env2, "phase", _phase);
        }
        ntl_live_run_ast(_ast, _env2, _path);
    }
    catch (e) { ntl_log("loop", "[Exception isolated] " + string(e)); }
    if (global.ntl_lua_err != "")
    {
        ntl_log("loop", "[Error] " + global.ntl_lua_err);
        global.ntl_lua_err = "";
    }
}
return 1;
