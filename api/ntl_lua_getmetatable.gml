/// ntl_lua_getmetatable(t) -- get the metatable (undefined when there is none)
///
/// ⚠️ key point: on an **invalid handle** ds_map_exists throws "Data structure with index does not exist",
///    it does not return false. So the handle must be confirmed valid with ds_exists first.
///    (os.clock hit this: the handle was dead while fetching the metatable of the os table)
var _t = argument[0];
if (_t == undefined || !is_real(_t)) return undefined;
if (!ds_exists(_t, ds_type_map)) return undefined;
if (!ds_map_exists(_t, "_ntlmt")) return undefined;
return ds_map_find_value(_t, "_ntlmt");
