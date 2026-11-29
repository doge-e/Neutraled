/// ntl_console_hp_get() - read the current HP (returns -1 when not found)
var _m = ntl_console_hp_find();
if (_m == -1) return -1;
var _n = string(ds_map_find_value(_m, "name"));
if (ds_map_find_value(_m, "kind") == "global")
{
    if (!variable_global_exists(_n)) return -1;
    // ★ Crash fix from real testing: it may be an array (global.hp) and real(array) throws; treat non-numeric values as not found.
    var _gv = variable_global_get(_n);
    if (!is_real(_gv)) return -1;
    return _gv;
}
var _oi = asset_get_index(string(ds_map_find_value(_m, "obj")));
var _inst = (_oi >= 0) ? instance_find(_oi, 0) : noone;
if (_inst == noone) return -1;
var _iv = variable_instance_get(_inst, _n);
if (!is_real(_iv)) return -1;
return _iv;
