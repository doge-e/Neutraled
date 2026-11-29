/// ntl_mod_require(modId) -- get another mod's export table (for cross-mod calls)
///
/// Usage (Lua):
///   local other = ntl_mod_require("frostveil.core")
///   other.do_something(1, 2)
///
/// Returns a Lua table: the functions and constants the mod registered through ntl_mod_export().
/// If the mod does not exist or is not enabled -> returns nil (callers should check for null)
var _id = string(argument[0]);
if (!variable_global_exists("ntl_mod_reg")) ntl_mod_registry_init();
if (!ds_map_exists(global.ntl_mod_reg, _id))
{
    ntl_log("mod", "[互操作] 找不到 mod: " + _id + "（可能未安装或未启用）");
    return undefined;
}
var _rec = ds_map_find_value(global.ntl_mod_reg, _id);
if (!is_real(_rec) || !ds_exists(_rec, ds_type_map)) return undefined;
return ds_map_find_value(_rec, "exports");
