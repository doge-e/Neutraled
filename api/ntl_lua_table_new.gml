/// ntl_lua_table_new() -- create a Lua table (backed by ds_map, with an array length cache)
var _t = ds_map_create();
ds_map_add(_t, "_ntlmt", 0);   // Metatable placeholder
ds_map_add(_t, "_ntln", 0);            // Array boundary (used by the # operator)
ntl_lua_table_register(_t);
return _t;
