/// ntl_menu_run(i) —— trigger the action of the i-th mod panel item (used inside the panel; 1 = it really ran)
var _m = ntl_menu_entry(argument[0]);
if (_m == -1) return 0;
var _act = string(ds_map_find_value(_m, "action"));
if (string_length(_act) <= 0) return 0;
var _sc = asset_get_index(_act);
if (_sc == -1)
{
    ntl_log("menu-api", "[API] script not found " + _act + " (id=" + string(ds_map_find_value(_m, "id")) + ")");
    return 0;
}
ntl_log("menu-api", "[API] triggered " + _act);
script_execute(_sc);
return 1;