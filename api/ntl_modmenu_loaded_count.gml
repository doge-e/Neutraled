/// ntl_modmenu_loaded_count() -- the number of mods **actually loaded** in this build.
/// Returns -1 = this build has no Neutraled/mods.json (old build / external chapter exe) => the caller falls back to the "installed" count.
/// May be called by the entry row every frame, so it caches (cleared and re-read by ntl_modmenu_open() when the panel opens).
/// ★ 2026-10-02 (user report: "shows 0 mods loaded"): the old implementation = if file_exists then array_length(loaded()),
///   which is always 0 when the manifest fails to parse (measured on hardware: file present, 11 entries, panel reported 0).
///   Now: when the manifest fails to parse it falls back to counting "Id" occurrences in the raw text; only **a missing file** returns -1.
if (!variable_global_exists("ntl_modmenu_loaded_count_cache")) global.ntl_modmenu_loaded_count_cache = -2;
if (global.ntl_modmenu_loaded_count_cache != -2) return global.ntl_modmenu_loaded_count_cache;

var _p = string(working_directory) + "Neutraled/mods.json";
if (!file_exists(_p))
{
    global.ntl_modmenu_loaded_count_cache = -1;
    return -1;
}
var _n = array_length(ntl_modmenu_loaded());
if (_n <= 0)
{
    var _txt = ntl_live_file_read(_p);
    _n = string_count("\"Id\"", _txt) + string_count("\"id\"", _txt);
    if (_n <= 0) _n = -1;   // The fallback could not count either => let the caller fall back to the "installed" count instead of lying with 0
}
global.ntl_modmenu_loaded_count_cache = _n;
return _n;
