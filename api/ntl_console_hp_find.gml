/// ntl_console_hp_find() - best-effort lookup of the player HP variable (used by the hp / god commands)
/// Returns ds_map{ kind(global|inst), obj, name, maxname, where } or -1 (not found)
var _globals = [["hp", "maxhp"], ["myhp", "mymaxhp"], ["player_hp", "player_maxhp"], ["global_hp", "global_maxhp"]];
for (var _i = 0; _i < array_length(_globals); _i += 1)
{
    var _n = _globals[_i][0];
    if (variable_global_exists(_n))
    {
        // ★ Crash fix after real testing on 2026-09-28: a variable of that name may be an **array** (DELTARUNE's global.hp is),
        //   it used to return as soon as the name "exists" ⇒ the later real(array) threw "REAL argument incorrect type array",
        //   and god is called every frame in the Step event ⇒ try/catch cannot catch it ⇒ the game is killed with a Code Error.
        if (!is_real(variable_global_get(_n))) continue;
        var _m = ds_map_create();
        ds_map_add(_m, "kind", "global");
        ds_map_add(_m, "obj", "");
        ds_map_add(_m, "name", _n);
        ds_map_add(_m, "maxname", _globals[_i][1]);
        ds_map_add(_m, "where", "global." + _n);
        return _m;
    }
}
var _objs = ["obj_heart", "obj_player", "obj_dw_player", "obj_kris"];
for (var _j = 0; _j < array_length(_objs); _j += 1)
{
    var _oi = asset_get_index(_objs[_j]);
    if (_oi < 0) continue;
    var _inst = instance_find(_oi, 0);
    if (_inst == noone) continue;
    if (!variable_instance_exists(_inst, "hp")) continue;
    if (!is_real(variable_instance_get(_inst, "hp"))) continue;   // ★ As above: a non-numeric value does not count as HP
    var _m2 = ds_map_create();
    ds_map_add(_m2, "kind", "inst");
    ds_map_add(_m2, "obj", _objs[_j]);
    ds_map_add(_m2, "name", "hp");
    ds_map_add(_m2, "maxname", variable_instance_exists(_inst, "maxhp") ? "maxhp" : "");
    ds_map_add(_m2, "where", _objs[_j] + ".hp");
    return _m2;
}
return -1;
