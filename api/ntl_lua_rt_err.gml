/// ntl_lua_rt_err(msg) -- record a run time error, with the "current execution context" attached
/// Needs global.ntl_ctx_module / ntl_ctx_event to locate it (set by run/require/emit)
if (!variable_global_exists("ntl_lua_err")) global.ntl_lua_err = "";
if (global.ntl_lua_err == "")
{
    var _msg = string(argument[0]);

    // assemble the context
    var _mod = variable_global_exists("ntl_ctx_module") ? string(global.ntl_ctx_module) : "";
    var _evt = variable_global_exists("ntl_ctx_event") ? string(global.ntl_ctx_event) : "";
    var _ctx = "";
    if (_mod != "") _ctx += _mod;
    if (_evt != "") _ctx += (_ctx != "" ? " / " : "") + _evt;

    // turn it into Chinese-friendly text
    var _friendly = "";
    try { _friendly = ntl_err_friendly(_msg, _ctx, -1); } catch (e) { _friendly = ""; }
    global.ntl_lua_err = (_friendly != "") ? _friendly : _msg;
}
return 0;
