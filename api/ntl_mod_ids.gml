/// ntl_mod_ids() - return an array of mod ids only (Lua table form, convenient for # and ipairs)
if (!variable_global_exists("ntl_mod_reg")) return ntl_lua_table_new();
var _keys = ntl_dsmap_keys(global.ntl_mod_reg);
var _t = ntl_lua_table_new();
for (var _i = 0; _i < array_length(_keys); _i += 1)
    ntl_lua_table_set(_t, _i + 1, string(_keys[_i]));
return _t;
