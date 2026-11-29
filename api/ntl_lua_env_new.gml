/// ntl_lua_env_new(parent) —— create a new scope (the global scope when parent is undefined)
var _e = ds_map_create();
ds_map_add(_e, "_ntlp", argument[0]);
return _e;
