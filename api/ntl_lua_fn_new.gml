/// ntl_lua_fn_new(node, env) -- create a function value from a function node
var _node = argument[0];
var _env = argument[1];
var _fn = ds_map_create();
ds_map_add(_fn, "_ntlfn", 1);          // marker: Lua function
// ★ Key point: it must be registered in ntl_lua_tables, otherwise ntl_lua_is_fn's safety filter rejects it
//   (the symptom: a function obtained across mods "cannot be called", and the return value becomes __host:<variable name>)
ntl_lua_table_register(_fn);
ds_map_add(_fn, "params", ds_map_find_value(_node, "params"));
ds_map_add(_fn, "vararg", ds_map_find_value(_node, "vararg"));
ds_map_add(_fn, "body", ds_map_find_value(_node, "body"));
ds_map_add(_fn, "env", _env);           // closure environment
ds_map_add(_fn, "name", "");
return _fn;
