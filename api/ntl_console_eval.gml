/// ntl_console_eval(expr) -- evaluate an arbitrary expression with Lua (a fine development/debugging tool)
/// Example: eval 1+2 / eval Kristal.getFlag("wr_set") / eval ntl_sprite_resolve(5)
var _expr = string(argument[0]);
if (string_length(_expr) <= 0)
{
    ntl_console_log(ntl_t("eval.u"));
    return 0;
}

// Wrap as "local __r = (expression)" to get the value
//   ★ When the expression errors, execution is **not** aborted (ntl_lua_rt_err records the error and continues); __r is then unassigned,
//   and looking up an undefined global falls back to the placeholder "__host:__r" (not nil) -> the old form printed a fake "= __host:__r" line first,
//   drowning the real [eval failed]. Here that placeholder is filtered out (the chance a real result equals this string exactly is negligible).
var _src = "local __r = (" + _expr + ")\nlocal __s = tostring(__r)\nif __s ~= \"__host:__r\" then ntl_console_log(\"= \" .. __s) end";

// Global Lua environment (shared with live scripts; created on demand on early calls)
if (!variable_global_exists("ntl_lua_globals"))
{
    global.ntl_lua_globals = ntl_lua_table_new();
    ntl_lua_stdlib();
}
else if (!ds_map_exists(global.ntl_lua_globals, "sprint_check")) ntl_lua_stdlib();
if (!variable_global_exists("ntl_lua_env")) global.ntl_lua_env = ntl_lua_env_new(global.ntl_lua_globals);

global.ntl_lua_err = "";
global.ntl_lua_unknown = "";
try
{
    // Go straight through the Lua compile path: ntl_live_compile only takes the Lua branch for paths ending in .lua,
    // while "<eval>" falls into the NTL parser (NTL does not support local).
    // The pre-fix form ntl_live_compile(_src, "<eval>") had the arguments reversed and lacked the cache -> eval always reported [eval error].
    var _lc = ntl_lua_compile(_src);
    if (ds_map_find_value(_lc, "ok") != 1)
    {
        ntl_console_log(ntl_t("out.syntax") + string(ds_map_find_value(_lc, "err")));
        ds_map_destroy(_lc);
        return 0;
    }
    ntl_lua_ev_block(global.ntl_lua_env, ds_map_find_value(_lc, "ast"));
    ds_map_destroy(_lc);
}
catch (e)
{
    ntl_console_log(ntl_t("eval.exc") + string(e));
    return 0;
}
if (global.ntl_lua_err != "")
{
    ntl_console_log(ntl_t("eval.fail") + ntl_err_friendly(global.ntl_lua_err, "<eval>", -1));
    global.ntl_lua_err = "";
}
// ★ This used to miss the "called a nonexistent function" failure: ntl_call_host only writes a log and does not set ntl_lua_err,
//   so eval instance_number(obj_time) printed **nothing** on the console (the user thought the command did nothing).
if (global.ntl_lua_unknown != "")
{
    ntl_console_log(ntl_ts("eval.unknown", [global.ntl_lua_unknown]));
    global.ntl_lua_unknown = "";
}
return 0;
