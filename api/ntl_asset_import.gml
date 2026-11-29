/// ntl_asset_import(modId, name, kind) -- get an asset exported by another mod
///
/// Usage (mod B):
///   local spr = ntl_asset_import("a.mod", "kris_custom")              -- find automatically
///   local spr = ntl_asset_import("a.mod", "kris_custom", "sprite")    -- specify the type
var _modId = string(argument[0]);
var _name = string(argument[1]);
var _kind = (argument_count > 2) ? string_lower(string(argument[2])) : "";

if (!variable_global_exists("ntl_asset_reg"))
{
    ntl_log("asset", "[Shared] Asset registry does not exist");
    return undefined;
}
if (!ds_map_exists(global.ntl_asset_reg, _modId))
{
    ntl_log("asset", "[Shared] mod not found: " + _modId);
    return undefined;
}
var _mod = ds_map_find_value(global.ntl_asset_reg, _modId);

// Type given -> look it up directly
if (_kind != "")
{
    if (!ds_map_exists(_mod, _kind)) return undefined;
    var _km = ds_map_find_value(_mod, _kind);
    if (!is_real(_km) || !ds_exists(_km, ds_type_map)) return undefined;
    if (!ds_map_exists(_km, _name)) return undefined;
    return ds_map_find_value(_km, _name);
}

// Not given -> search every type (sprite first)
var _order = ["sprite", "sound", "object", "map", "path", "data"];
for (var _i = 0; _i < array_length(_order); _i += 1)
{
    if (!ds_map_exists(_mod, _order[_i])) continue;
    var _km2 = ds_map_find_value(_mod, _order[_i]);
    if (!is_real(_km2) || !ds_exists(_km2, ds_type_map)) continue;
    if (ds_map_exists(_km2, _name))
    {
        ntl_log("asset", "[Shared] " + _modId + "'s " + _order[_i] + ":" + _name + " fetched");
        return ds_map_find_value(_km2, _name);
    }
}
ntl_log("asset", "[Shared] asset not found: " + _modId + "/" + _name);
return undefined;
