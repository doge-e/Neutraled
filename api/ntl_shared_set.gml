/// ntl_shared_set(key, value) -- cross-mod shared state bus (any mod can read/write)
/// Purpose: mod A sets a state, mod B reads it and reacts (neither needs to depend on the other's code)
if (!variable_global_exists("ntl_shared")) global.ntl_shared = ds_map_create();
var _k = string(argument[0]);
var _v = (argument_count > 1) ? argument[1] : undefined;
if (ds_map_exists(global.ntl_shared, _k)) ds_map_replace(global.ntl_shared, _k, _v);
else ds_map_add(global.ntl_shared, _k, _v);
return _v;
