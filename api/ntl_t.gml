/// ntl_t(key) - fetch the text in the current language (only for content newly added by Neutraled)
/// Returns the key itself when not found (makes missing translations easy to spot)
var _key = string(argument[0]);
if (!variable_global_exists("ntl_i18n")) return _key;
var _lang = variable_global_exists("ntl_lang") ? string(global.ntl_lang) : "zh";
if (!ds_map_exists(global.ntl_i18n, _lang)) return _key;
var _tbl = ds_map_find_value(global.ntl_i18n, _lang);
if (!is_real(_tbl) || !ds_exists(_tbl, ds_type_map)) return _key;
if (!ds_map_exists(_tbl, _key)) return _key;
return string(ds_map_find_value(_tbl, _key));