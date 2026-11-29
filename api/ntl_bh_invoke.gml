/// ntl_bh_invoke(rec, args, origValue) -- invoke one built-in function hook
/// returns [handled, value]
var _rec = argument[0];
var _args = argument[1];
var _orig = (argument_count > 2) ? argument[2] : undefined;

global.ntl_lua_err = "";
var _v = undefined;
try { _v = ntl_hook_run_lua(ds_map_find_value(_rec, "script"), ds_map_find_value(_rec, "handler"), _args, _rec); }
catch (_e) { ntl_log("bh", "[hook exception isolated] " + string(_e)); return [0, undefined]; }

if (global.ntl_lua_err != "")
{
    ntl_log("bh", "[hook error] " + string(global.ntl_lua_err));
    global.ntl_lua_err = "";
    return [0, undefined];
}

// nil -> do not take over
if (_v == undefined) return [0, undefined];

// non-nil, and override/pre -> take over; post -> replace the return value
var _mode = ds_map_find_value(_rec, "mode");
if (_mode == "post") return [0, undefined];   // the post return value is handled in the wrapper
return [1, _v];
