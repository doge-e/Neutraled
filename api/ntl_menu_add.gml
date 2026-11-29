/// ntl_menu_add(id, label, value, action, desc, owner) -- add an item to the Mod settings panel main list (mod developer API)
/// label/value take literal text, or "i18n:<key>" to go through the i18n table; action is a script name (called when the player presses Z/Enter), empty string = display only.
/// owner (optional, 6th parameter) = which mod this switch belongs to (e.g. "60fps_layer") --
///   the panel collects these items under the group header "── <owner> ──" and indents them one level,
///   so the player can tell at a glance which switches belong to mods, and to which mod (user request).
///   Items without owner go into the generic group "Mod options".
/// Calling again with the same id = overwrite (a hot reload never shows two rows). Example:
///   ntl_menu_add("mymod.speed", "i18n:mymod.speed", "2x", "mymod_toggle_speed", "i18n:mymod.d_speed", "mymod");
if (!variable_global_exists("ntl_menu_mods")) global.ntl_menu_mods = ds_list_create();
var _id = string(argument[0]);
var _label = (argument_count > 1) ? string(argument[1]) : _id;
var _value = (argument_count > 2) ? string(argument[2]) : "";
var _action = (argument_count > 3) ? string(argument[3]) : "";
var _desc = (argument_count > 4) ? string(argument[4]) : "";      // This item's description line (drawn in the description area at the panel bottom)
var _owner = (argument_count > 5) ? string(argument[5]) : "";     // Owning mod (for the group header)
for (var _i = 0; _i < ds_list_size(global.ntl_menu_mods); _i += 1)
{
    var _m = ds_list_find_value(global.ntl_menu_mods, _i);
    if (string(ds_map_find_value(_m, "id")) == _id)
    {
        ds_map_replace(_m, "label", _label);
        ds_map_replace(_m, "value", _value);
        ds_map_replace(_m, "action", _action);
        if (argument_count > 4) ds_map_replace(_m, "desc", _desc);
        if (argument_count > 5) ds_map_replace(_m, "owner", _owner);
        if (!variable_global_exists("ntl_modmenu_rows_cache")) global.ntl_modmenu_rows_cache = undefined;
        global.ntl_modmenu_rows_cache = undefined;                // Row contents changed, invalidate the cache
        return 1;
    }
}
var _e = ds_map_create();
ds_map_add(_e, "id", _id);
ds_map_add(_e, "label", _label);
ds_map_add(_e, "value", _value);
ds_map_add(_e, "action", _action);
ds_map_add(_e, "desc", _desc);
ds_map_add(_e, "owner", _owner);
ds_list_add(global.ntl_menu_mods, _e);
global.ntl_modmenu_rows_cache = undefined;                        // Row contents changed, invalidate the cache
ntl_log("menu-api", "[API] Panel item registered: " + _id + ((string_length(_owner) > 0) ? ("(mod: " + _owner + ")") : ""));
return 1;
