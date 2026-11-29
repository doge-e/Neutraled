/// ntl_menu_run_script(name) -- run one panel item's action by script name (the internal implementation of the mod interface ntl_menu_add)
/// Returns 1 = ran successfully; 0 = script not found (the panel shows a "read-only" hint and never fails silently).
/// Difference from ntl_menu_run(index): the index drifts once group headers are inserted, so the panel calls by script name.
var _sn = string(argument[0]);
if (string_length(_sn) <= 0) return 0;
var _sc = asset_get_index(_sn);
if (_sc == -1)
{
    ntl_log("menu-api", "[API] Script not found " + _sn + " (panel item action)");
    return 0;
}
script_execute(_sc);
return 1;
