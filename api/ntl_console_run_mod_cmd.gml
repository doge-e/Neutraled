/// ntl_console_run_mod_cmd(rec, fullName, rest) -- run a console command registered by a mod
var _rec = argument[0];
var _full = string(argument[1]);
var _rest = string(argument[2]);

var _handler = string(ds_map_find_value(_rec, "handler"));
var _mod = string(ds_map_find_value(_rec, "mod"));

if (_handler == "")
{
    ntl_console_log(ntl_ts("modcmd.nohandler", [_full]));
    return 0;
}

// locate the script: mod directory + handler
var _path = _handler;
if (string_pos("/", _path) <= 0 && string_pos("\\", _path) <= 0) _path = "console/" + _path;

// prefer looking under the mod directory
if (!variable_global_exists("ntl_mod_reg"))
{
    ntl_console_log(ntl_t("modcmd.noreg"));
    return 0;
}

// find this mod's directory in ntl_live_mods
var _dir = "";
if (variable_global_exists("ntl_live_mods"))
{
    var _n = ds_list_size(global.ntl_live_mods);
    for (var _i = 0; _i < _n; _i += 1)
    {
        var _e = ds_list_find_value(global.ntl_live_mods, _i);
        if (string(ds_map_find_value(_e, "name")) == _mod)
        {
            _dir = string(ds_map_find_value(_e, "dir"));
            break;
        }
    }
}
if (_dir == "") { ntl_console_log(ntl_ts("modcmd.nodir", [_mod])); return 0; }

var _fullPath = _dir + _path;
if (!file_exists(_fullPath)) { ntl_console_log(ntl_ts("modcmd.noscript", [_fullPath])); return 0; }

// execute (in the mod's context)
global.ntl_console_arg = _rest;
global.ntl_current_mod = _mod;
global.ntl_ctx_module = _mod;
try
{
    var _src = ntl_live_file_read(_fullPath);
    // ★ 2026-11-04 fix: argument order (signature path, src, cache) + the Lua result has no "ok" key →
    //   console commands registered by mods used to **report a syntax error every time / or die with a Code Error**.
    var _lc = ds_map_create();
    var _ast = ntl_live_compile(_fullPath, _src, _lc);
    if (_ast == undefined)
    {
        ds_map_destroy(_lc);
        ntl_console_log(ntl_ts("modcmd.syntax", [_fullPath]));
        return 0;
    }
    if (global.ntl_last_was_lua == 1)
    {
        if (!variable_global_exists("ntl_lua_globals")) { global.ntl_lua_globals = ntl_lua_table_new(); ntl_lua_stdlib(); }
        var _env = ntl_lua_env_new(global.ntl_lua_globals);
        ntl_lua_env_declare(_env, "arg", _rest);
        ntl_lua_env_declare(_env, "args", ntl_live_split_args(_rest));
        ntl_lua_env_declare(_env, "__mod_dir", _dir);
        ntl_lua_ev_block(_env, ds_map_find_value(_ast, "ast"));
    }
    else
    {
        var _nenv = ntl_e_new_env();
        ntl_e_env_set(_nenv, "arg", _rest);
        ntl_e_env_set(_nenv, "args", ntl_live_split_args(_rest));
        ntl_e_env_set(_nenv, "__mod_dir", _dir);
        global.ntl_live_budget = 200000;
        ntl_ex(_ast, _nenv);
    }
    ds_map_destroy(_lc);
}
catch (e) { ntl_console_log(ntl_ts("modcmd.exc", [e])); }
if (global.ntl_lua_err != "")
{
    ntl_console_log(ntl_ts("modcmd.err", [global.ntl_lua_err]));
    global.ntl_lua_err = "";
}
return 1;
