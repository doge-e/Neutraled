/// ntl_mod_list() -- list all registered mods (interop view)
/// ★ Returns a Lua table (array form), so Lua can use #mods and ipairs to iterate it
if (!variable_global_exists("ntl_mod_reg")) return ntl_lua_table_new();
var _keys = ntl_dsmap_keys(global.ntl_mod_reg);

// returns a Lua table: each element is { id, exports }
var _t = ntl_lua_table_new();
for (var _i = 0; _i < array_length(_keys); _i += 1)
{
    var _rec = ds_map_find_value(global.ntl_mod_reg, _keys[_i]);
    if (!is_real(_rec) || !ds_exists(_rec, ds_type_map)) continue;
    var _exp = ds_map_find_value(_rec, "exports");
    var _item = ntl_lua_table_new();
    ntl_lua_table_set(_item, "id", string(_keys[_i]));
    ntl_lua_table_set(_item, "exports", ntl_lua_table_count(_exp));
    ntl_lua_table_set(_t, _i + 1, _item);
}
return _t;
