/// ntl_console_mod_dir(id, name) - look up the directory name of a loaded mod under Neutraled/mods/ (returns "" when not found)
/// Reuses ntl_modmenu_modinfo() (the same matching rules the panel uses: case/space/underscore/dot insensitive + Id segment matching)
var _id = (argument_count > 0) ? string(argument[0]) : "";
var _nm = (argument_count > 1) ? string(argument[1]) : "";
if (_id == "" && _nm == "") return "";

var _dirs = ntl_modmenu_mods();
var _res = "";
try
{
    for (var _i = 0; _i < array_length(_dirs); _i += 1)
    {
        var _d = string(_dirs[_i]);
        var _mi = ntl_modmenu_modinfo(_d);
        if (!is_array(_mi)) continue;
        var _dn = string(_mi[1]);
        // 1) exact hit on the display name (same matching as the panel)
        if (_nm != "" && _dn == _nm) { _res = _d; break; }
        // 2) fall back to normalized Id comparison (case/dot/underscore insensitive)
        if (_id != "" && ntl_keynorm(_d) == ntl_keynorm(_id)) { _res = _d; break; }
        // 3) fall back to Id segment comparison (the directory dojo hits segment 2 of the Id "converted.dojo.xanzo1")
        if (_id != "") {
            var _seg = _id;
            while (string_length(_seg) > 0)
            {
                var _p = string_pos(".", _seg);
                var _one = (_p > 0) ? string_copy(_seg, 1, _p - 1) : _seg;
                _seg = (_p > 0) ? string_delete(_seg, 1, _p) : "";
                if (string_length(_one) > 0 && ntl_keynorm(_one) == ntl_keynorm(_d)) { _res = _d; break; }
            }
            if (_res != "") break;
        }
    }
}
catch (e) { ntl_log("console", "[ntl] ntl_console_mod_dir failed to list directory: " + string(e)); }
return _res;
