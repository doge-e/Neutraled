/// ntl_console_hp_fill() -- fill HP to max (called every frame by god; stays silent if not found)
// ★ 2026-09-28 measured crash fix (god killed the game): this function is called every frame from the Step event by ntl_console_power_tick,
//   where try/catch could not contain it => any throw made the game pop a Code Error and die. It is now wrapped in try/catch as a whole,
//   so the worst case is "not filled this time" and never takes the game down; non-numeric HP/MAXHP variables are ignored.
try
{
    var _m = ntl_console_hp_find();
    if (_m == -1) return 0;
    var _mx = string(ds_map_find_value(_m, "maxname"));
    var _target = 999;
    if (_mx != "")
    {
        if (ds_map_find_value(_m, "kind") == "global")
        {
            if (variable_global_exists(_mx))
            {
                var _gv2 = variable_global_get(_mx);
                if (is_real(_gv2)) _target = _gv2;
            }
        }
        else
        {
            var _oi = asset_get_index(string(ds_map_find_value(_m, "obj")));
            var _inst = (_oi >= 0) ? instance_find(_oi, 0) : noone;
            if (_inst != noone && variable_instance_exists(_inst, _mx))
            {
                var _iv2 = variable_instance_get(_inst, _mx);
                if (is_real(_iv2)) _target = _iv2;
            }
        }
    }
    var _cur = ntl_console_hp_get();
    if (_cur < 0) return 0;
    if (_cur >= _target) return 0;
    return ntl_console_hp_set(_target);
}
catch (e)
{
    ntl_log("power", "hp_fill failed (ignored; does not affect the game): " + string(e));
    return 0;
}
