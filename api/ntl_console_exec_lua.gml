/// ntl_console_exec_lua(src) -- execute a piece of Lua code (several statements allowed; differs from eval in that no expression is evaluated here)
/// Example: exec ntl_console_log("hi")   /   exec local a = 1  (whereas eval would be eval 1+2)
var _src = string(argument[0]);
if (string_length(string_trim(_src)) <= 0)
{
    ntl_console_log(ntl_t("cmd.exec.u"));
    return 0;
}

// Shares the same global Lua environment with eval (created on demand on an early call)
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
    ntl_console_log(ntl_t("exec.exc") + string(e));
    return 0;
}
if (global.ntl_lua_err != "")
{
    ntl_console_log(ntl_t("exec.fail") + ntl_err_friendly(global.ntl_lua_err, "<exec>", -1));
    global.ntl_lua_err = "";
}
else if (global.ntl_lua_unknown != "")
{
    // Same as with eval: calling a function that does not exist **must not** report "executed"
    ntl_console_log(ntl_ts("eval.unknown", [global.ntl_lua_unknown]));
    global.ntl_lua_unknown = "";
}
else ntl_console_log(ntl_t("exec.ok"));
return 0;
