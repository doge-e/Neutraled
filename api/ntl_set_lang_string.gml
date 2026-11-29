// ntl_set_lang_string(key, text) -- register a text override and write it into global.lang_map **immediately**
// Old behavior: only wrote global.ntl_lang_overrides and took effect only when ntl_apply_lang_overrides ran in Step;
//         and that ran only once on frame 2 -- mods that come later (hot reload / late on_init) could never change the game text.
var _key = string(argument[0]);
var _txt = (argument_count > 1) ? string(argument[1]) : "";
if (!variable_global_exists("ntl_lang_overrides")) global.ntl_lang_overrides = ds_map_create();
ds_map_replace(global.ntl_lang_overrides, _key, _txt);

// ★ F5 wiring: effective immediately (overrides take precedence over lang_map, see ntl_get_lang_string)
var _applied = 0;
try
{
    if (variable_global_exists("lang_map"))
    {
        if (ds_map_exists(global.lang_map, _key)) ds_map_replace(global.lang_map, _key, _txt);
        else ds_map_add(global.lang_map, _key, _txt);
        _applied = 1;
    }
    if (variable_global_exists("lang_missing_map") && ds_map_exists(global.lang_missing_map, _key))
        ds_map_delete(global.lang_missing_map, _key);
}
catch (e) { ntl_log("i18n", "[ntl] ntl_set_lang_string.gml apply failed: " + string(e)); }

ntl_log("i18n", "[Override] " + _key + " = " + _txt + " (written to lang_map=" + string(_applied) + ")");
return 1;
