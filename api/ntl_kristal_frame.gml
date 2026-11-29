/// ntl_kristal_frame() —— per-frame call into Kristal mod callbacks (postUpdate / update)
/// called by the per-frame flow in Step_1 so a mod's per-frame logic really runs
if (!variable_global_exists("ntl_lua_globals")) return 0;
if (!variable_global_exists("ntl_lua_env")) return 0;

var _mod = ntl_lua_table_get(global.ntl_lua_globals, "Mod");
if (_mod == undefined || !is_real(_mod)) return 0;

global.ntl_lua_err = "";
var _called = 0;

// postUpdate (Kristal's after-world-update callback)
var _pu = ntl_lua_index_get(_mod, "postUpdate");
if (_pu != undefined && (ntl_lua_is_fn(_pu) || is_string(_pu)))
{
    ntl_lua_call(_pu, [_mod]);
    _called += 1;
}

// update (the more common per-frame callback)
var _up = ntl_lua_index_get(_mod, "update");
if (_up != undefined && (ntl_lua_is_fn(_up) || is_string(_up)))
{
    ntl_lua_call(_up, [_mod]);
    _called += 1;
}

if (global.ntl_lua_err != "")
{
    ntl_log("kristal", "[frame] " + global.ntl_lua_err);
    global.ntl_lua_err = "";
}
return _called;
