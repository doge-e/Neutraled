/// ntl_lua_ev_block(env, stmts) -- execute a statement block in order, returning immediately on a control-flow signal
/// ★ Crash isolation: the outermost level wraps try/catch, so any interpreter internal exception is caught and the game never crashes.
///   global.ntl_lua_depth counts the depth, and only the outermost level sets up try/catch (avoiding the performance cost of recursion).
var _env = argument[0];
var _stmts = argument[1];
if (_stmts == undefined) return undefined;
var _last = undefined;

// optional tracing (config: debug_live or set_global("ntl_lua_trace", 1))
var _trace = (variable_global_exists("ntl_lua_trace") && global.ntl_lua_trace == 1) ? 1 : 0;

if (!variable_global_exists("ntl_lua_depth")) global.ntl_lua_depth = 0;
global.ntl_lua_depth += 1;
var _isOuter = (global.ntl_lua_depth == 1);

if (_isOuter)
{
    // ===== outermost level: crash isolation =====
    try
    {
        for (var _i = 0; _i < array_length(_stmts); _i += 1)
        {
            if (_trace) ntl_log("lua", "[trace] stmt " + string(_i) + " k=" + string(ds_map_find_value(_stmts[_i], "k")));
            var _r = ntl_lua_ev_stat(_env, _stmts[_i]);
            if (ntl_lua_is_ctrl(_r)) { global.ntl_lua_depth -= 1; return _r; }
            _last = _r;
        }
    }
    catch (_e)
    {
        global.ntl_lua_depth = 0;
        ntl_log("lua", "===== Lua interpreter exception isolated (game continues) =====");
        ntl_log("lua", "  error: " + string(_e));
        if (variable_global_exists("ntl_ctx_module"))
            ntl_log("lua", "  module: " + string(global.ntl_ctx_module));
        if (variable_global_exists("ntl_ctx_event"))
            ntl_log("lua", "  event: " + string(global.ntl_ctx_event));
        ntl_log("lua", "  hint: run reload in the console to reload scripts, or check this script's recent changes");
        global.ntl_lua_err = "";
        return undefined;
    }
    global.ntl_lua_depth -= 1;
    return _last;
}

// ===== inner level: normal execution (no repeated try/catch needed) =====
for (var _j = 0; _j < array_length(_stmts); _j += 1)
{
    if (_trace) ntl_log("lua", "[trace] stmt " + string(_j) + " k=" + string(ds_map_find_value(_stmts[_j], "k")));
    var _rr = ntl_lua_ev_stat(_env, _stmts[_j]);
    if (ntl_lua_is_ctrl(_rr)) { global.ntl_lua_depth -= 1; return _rr; }
    _last = _rr;
}
global.ntl_lua_depth -= 1;
return _last;
