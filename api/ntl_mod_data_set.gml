/// ntl_mod_data_set(key, value) -- **persistent data** shared between mods (persisted to disk)
///
/// Difference from ntl_shared_set:
///   shared_set -> an in-memory shared variable (gone when the game restarts)
///   data_set   -> written to disk (Neutraled/mods-shared.json), still there after a restart
///
/// Use: share progress, unlock state and configuration between mods
var _key = string(argument[0]);
var _val = (argument_count > 1) ? argument[1] : undefined;
if (!variable_global_exists("ntl_mod_data")) global.ntl_mod_data = ds_map_create();
if (ds_map_exists(global.ntl_mod_data, _key)) ds_map_replace(global.ntl_mod_data, _key, _val);
else ds_map_add(global.ntl_mod_data, _key, _val);
global.ntl_mod_data_dirty = 1;
return 1;
