/// ntl_mod_data_get(key) -- read persistent data shared between mods
if (!variable_global_exists("ntl_mod_data")) return undefined;
var _key = string(argument[0]);
if (!ds_map_exists(global.ntl_mod_data, _key)) return undefined;
return ds_map_find_value(global.ntl_mod_data, _key);
