/// ntl_oev_run(objName, eventName, self, mode) -- run time dispatch for object event hooks
/// Returns [handled, value]:
///   handled=1 -> the wrapper returns value directly and skips the original event code (override mode only)
///   handled=0 -> continue executing the original event code
var _obj = string(argument[0]);
var _evt = string(argument[1]);
var _self = argument[2];
var _mode = string(argument[3]);

if (!variable_global_exists("ntl_oev")) return [0, undefined];
var _key = _obj + ":" + _evt;
if (!ds_map_exists(global.ntl_oev, _key)) return [0, undefined];

var _list = ds_map_find_value(global.ntl_oev, _key);
var _n = ds_list_size(_list);
if (_n <= 0) return [0, undefined];

for (var _i = 0; _i < _n; _i += 1)
{
    var _rec = ds_list_find_value(_list, _i);
    if (ds_map_find_value(_rec, "mode") != _mode) continue;

    var _hpath = ds_map_find_value(_rec, "handler");
    var _mdir = ds_map_find_value(_rec, "moddir");
    var _full = (_mdir != "") ? (_mdir + "/" + _hpath) : _hpath;

    global.ntl_lua_err = "";
    var _v = undefined;
    try
    {
        // ★ 2026-11-04 fix: it used to call ntl_live_compile(_src, _full) (the signature is path, src, cache) ->
        //   cache=undefined caused a Code Error outright, and syntax errors were judged with ds_map_find_value(_ast,"ok")
        //   (the Lua compile result has no "ok" key) -> object event hooks **never ran at all**.
        //   Also _v was never assigned -> override mode would not take over even if the script returned a value.
        //   Now it goes through ntl_lua_fastpath (path + mtime cache), so per-frame hooks are not re-parsed.
        var _fp = ntl_lua_fastpath(_full);
        if (_fp == undefined)
        {
            ntl_log("oev", "[Warning] Not found or compile failed: " + _full);
            continue;
        }
        var _ast = ds_map_find_value(_fp, "ast");
        global.ntl_last_was_lua = ds_map_find_value(_fp, "lua");
        // Independent environment + injected host (Lua uses a table environment, NTL uses an NTL environment)
        if (global.ntl_last_was_lua == 1)
        {
            if (!variable_global_exists("ntl_lua_globals")) { global.ntl_lua_globals = ntl_lua_table_new(); ntl_lua_stdlib(); }
            var _env = ntl_lua_env_new(global.ntl_lua_globals);
            ntl_lua_env_declare(_env, "self", _self);
            ntl_lua_env_declare(_env, "object_name", _obj);
            ntl_lua_env_declare(_env, "event_name", _evt);
            ntl_lua_env_declare(_env, "hook_mode", _mode);
            _v = ntl_lua_ev_block(_env, ds_map_find_value(_ast, "ast"));
        }
        else
        {
            var _nenv = ntl_e_new_env();
            ntl_e_env_set(_nenv, "self", _self);
            ntl_e_env_set(_nenv, "object_name", _obj);
            ntl_e_env_set(_nenv, "event_name", _evt);
            ntl_e_env_set(_nenv, "hook_mode", _mode);
            global.ntl_live_budget = 200000;
            _v = ntl_ex(_ast, _nenv);
        }
    }
    catch (_e)
    {
        ntl_log("oev", "[hook exception isolated] " + string(_e));
        continue;
    }

    if (global.ntl_lua_err != "")
    {
        ntl_log("oev", "[hook error] " + string(global.ntl_lua_err));
        global.ntl_lua_err = "";
        continue;
    }

    // override mode: a non-nil return takes over
    if (_mode == "override" && _v != undefined) return [1, _v];
}
return [0, undefined];
