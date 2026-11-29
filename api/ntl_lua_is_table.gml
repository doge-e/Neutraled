/// ntl_lua_is_table(v) -- precisely tell whether a value is a Lua table
/// GML ds_map handles are reals, indistinguishable from ordinary numbers; so every Lua table is registered at creation time in
/// global.ntl_lua_tables, and this checks the registry (more reliable than probing key names)
var _v = argument[0];
if (!is_real(_v)) return 0;
if (!variable_global_exists("ntl_lua_tables")) return 0;
return ds_map_exists(global.ntl_lua_tables, string(_v));
