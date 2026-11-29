/// ntl_theme_c(name) -- get a theme color (GameMaker BGR integer); returns the built-in default when there is no theme file.
/// Defaults = the constants that used to be hard-coded in draw_set_color before the rework -> pixel-identical when no theme is installed.
/// The first call lazily loads Neutraled/console-theme.json (saves inserting a line in scr_ntl_init).
if (!variable_global_exists("ntl_theme"))
{
    global.ntl_theme = ds_map_create();
    global.ntl_theme_checked = 0;
}
// Reads the file only on the first call (or when not probed yet) -- this function is called ~19 times per frame
if (!variable_global_exists("ntl_theme_checked") || global.ntl_theme_checked == 0) ntl_theme_load();
var _n = string_lower(string(argument[0]));
var _v = undefined;
try { _v = ds_map_find_value(global.ntl_theme, _n); } catch (e) { _v = undefined; }
if (!is_undefined(_v) && is_real(_v)) return _v;
switch (_n)
{
    case "fg":        return c_white;
    case "dim":       return c_dkgray;
    case "border":    return c_gray;
    case "accent":    return c_yellow;
    case "highlight": return c_ltgray;
    case "selection": return c_orange;
    case "ok":        return c_lime;
    case "warn":      return c_orange;
    case "error":     return c_red;
    case "panel":     return c_black;
    case "bg":        return c_black;
    default:          return c_white;
}
