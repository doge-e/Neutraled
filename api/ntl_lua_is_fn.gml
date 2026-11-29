/// ntl_lua_is_fn(v) —— whether this is a Lua function value
/// ⚠️ Critical: ds_map_exists throws a Code Error for an invalid handle (it does not return false),
///    so we must first check the "Lua object registry" to confirm it is a real Lua table, then probe for the function marker key.
var _v = argument[0];
if (!is_real(_v)) return 0;
if (!variable_global_exists("ntl_lua_tables")) return 0;
if (!ds_map_exists(global.ntl_lua_tables, string(_v))) return 0;   // ★ safety filter
if (!ds_map_exists(_v, "_ntlfn")) return 0;
return 1;
