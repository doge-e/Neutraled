/// ntl_modmenu_loaded() -- the mod list this build **actually loaded** (array, elements = struct: Id/Name/Version)
/// Source: <working_directory>Neutraled/mods.json, written by the builder into the **build directory** on every deploy
///   ★ 2026-10-02 (user feedback "shows 0 mods loaded") real root cause: the builder at the time wrote mods.json with the **default encoder**,
///     so mod names containing Chinese such as "Ice Veil" and "Localization Group" were written as \uXXXX escapes, and **GameMaker's json_parse cannot swallow \uXXXX**
///     (old pitfall 15, already measured with chapters.json) => json_parse throws => this function returns an empty array => the panel always shows "loaded 0".
///     Fixed on the builder side (Program.cs:2432 now uses Paths.Json); here the dual-form read + escape-count diagnostic is kept as a fallback.
///     Note: it is **not** "a top-level array cannot be read as an array" -- the top-level array form itself is fine, see the ntl_json_diag control group.
/// Unreadable (old build / external chapter exe) returns an empty array, and the caller falls back to showing the "installed" count.
/// Cache: global.ntl_modmenu_loaded_cache (cleared and re-read by ntl_modmenu_open() when the panel opens).
if (!variable_global_exists("ntl_modmenu_loaded_cache")) global.ntl_modmenu_loaded_cache = undefined;
if (!is_undefined(global.ntl_modmenu_loaded_cache)) return global.ntl_modmenu_loaded_cache;

var _out = [];
var _p = string(working_directory) + "Neutraled/mods.json";
global.ntl_modmenu_loaded_diag = "no file";
if (file_exists(_p))
{
    var _txt = ntl_live_file_read(_p);
    var _j = undefined;
    var _etype = "";
    try { _j = json_parse(_txt); } catch (e) { _etype = " error=1"; }
    var _kind = "undefined";
    if (is_array(_j)) _kind = "array[" + string(array_length(_j)) + "]";
    else if (is_struct(_j)) _kind = "struct";
    else if (is_string(_j)) _kind = "string";
    else if (is_real(_j)) _kind = "real";
    if (is_array(_j)) _out = _j;
    else if (is_struct(_j) && variable_struct_exists(_j, "mods"))
    {
        var _m = variable_struct_get(_j, "mods");
        if (is_array(_m)) _out = _m;
    }
    global.ntl_modmenu_loaded_diag = "chars=" + string(string_length(_txt)) + " escapes=" + string(string_count("\\u", _txt)) + " parsed=" + _kind + " entries=" + string(array_length(_out)) + _etype;
}
global.ntl_modmenu_loaded_cache = _out;
return _out;
