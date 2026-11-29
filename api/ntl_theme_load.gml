/// ntl_theme_load() -- read Neutraled/console-theme.json (written by ntl-builder --theme-use)
///
/// File format (matching Themes.cs on the builder side):
///   { "schema":1, "id":"dark", "name":"Dark (default)",
///     "colors":    { "bg":"#101014", ... 11 keys ... },
///     "colors_bgr":{ "bg":1315856, ... same keys -> (b<<16)|(g<<8)|r ... } }
///
/// Why colors_bgr: GameMaker colors are BGR integers, so the game side can just take the integer,
/// with no need to parse hex in GML (and therefore no possibility of a parse failure).
///
/// Missing/corrupt always means **keep the built-in default** (identical to the pre-change palette), so machines without a theme stay pixel-identical.
/// Return value: 1 = theme file read; 0 = absent/unusable (default palette).
if (!variable_global_exists("ntl_theme")) global.ntl_theme = ds_map_create();
if (!variable_global_exists("ntl_theme_id")) global.ntl_theme_id = "builtin";

global.ntl_theme_checked = 1;
var _rel = "Neutraled/console-theme.json";
var _txt = "";
var _cands = [ program_directory + _rel, string(working_directory) + _rel ];
for (var _i = 0; _i < array_length(_cands); _i++)
{
    if (file_exists(_cands[_i])) { _txt = ntl_live_file_read(_cands[_i]); break; }
}
if (_txt == "") return 0;

var _j = undefined;
try { _j = json_parse(_txt); } catch (e) { _j = undefined; }
if (_j == undefined) { ntl_log("theme", "[Error] console-theme.json parse failed, using default colors"); return 0; }

var _bgr = undefined;
try { _bgr = variable_struct_get(_j, "colors_bgr"); } catch (e1) { _bgr = undefined; }
if (_bgr == undefined) { ntl_log("theme", "[Warning] console-theme.json is missing colors_bgr, using default colors"); return 0; }

/// Only names it knows are accepted (order matches Themes.ColorKeys)
var _names = [ "bg", "panel", "fg", "dim", "border", "accent", "highlight", "selection", "ok", "warn", "error" ];
var _n = 0;
for (var _k = 0; _k < array_length(_names); _k++)
{
    var _nm = _names[_k];
    var _has = false;
    try { _has = variable_struct_exists(_bgr, _nm); } catch (e2) { _has = false; }
    if (!_has) continue;
    var _v = 0;
    try { _v = real(variable_struct_get(_bgr, _nm)); } catch (e3) { _v = 0; }
    // ★ ds_map_replace only replaces **existing** keys; on an empty map ds_map_add must be used, otherwise the theme never takes effect
    if (ds_map_exists(global.ntl_theme, _nm)) ds_map_replace(global.ntl_theme, _nm, _v);
    else ds_map_add(global.ntl_theme, _nm, _v);
    _n += 1;
}

var _id = "custom";
try { if (variable_struct_exists(_j, "id")) _id = string(variable_struct_get(_j, "id")); } catch (e4) { _id = "custom"; }
global.ntl_theme_id = _id;
ntl_log("theme", "Theme loaded: " + _id + " (" + string(_n) + " colors)");
return 1;
