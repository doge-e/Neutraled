/// ntl_modmenu_find_action(act) -- row index of the first action == act in the current view (returns 0 if not found)
/// Use: when returning from the language list to the main list it must stop on the "UI language" row, but the index must not be hard-coded --
/// the main list now inserts mod group headers, so indices drift.
var _a = string(argument[0]);
var _rows = ntl_modmenu_rows();
for (var _i = 0; _i < array_length(_rows); _i += 1)
{
    var _r = _rows[_i];
    if (array_length(_r) > 5 && string(_r[5]) == _a) return _i;
}
return 0;
