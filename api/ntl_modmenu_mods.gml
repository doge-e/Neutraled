/// ntl_modmenu_mods() -- scan the mod directories under Neutraled/mods/ (for panel display)
/// Returns a sorted string array; on scan failure an empty array (the panel shows "no mods installed").
var _out = [];
var _roots = [];
array_push(_roots, program_directory + "Neutraled/mods/");
array_push(_roots, program_directory + "Neutraled/mods");

for (var _r = 0; _r < array_length(_roots); _r += 1)
{
    var _root = _roots[_r];
    if (array_length(_out) > 0) break;
    try
    {
        var _fn = file_find_first(_root + "*", fa_directory);
        while (_fn != "" && _fn != -1)
        {
            var _nm = string(_fn);
            // GM returns directory names with a trailing separator
            while (string_length(_nm) > 0)
            {
                var _last = string_char_at(_nm, string_length(_nm));
                if (_last == "/" || _last == "\\") _nm = string_delete(_nm, string_length(_nm), 1);
                else break;
            }
            if (_nm != "" && _nm != "." && _nm != "..") array_push(_out, _nm);
            _fn = file_find_next();
        }
        file_find_close();
    }
    catch (e) { ntl_log("modmenu", "[Panel] Failed to scan mods directory: " + string(e)); }
}

// bubble sort (does not rely on array_sort's platform behavior, consistent with ntl_lang_list)
for (var _i = 0; _i < array_length(_out); _i += 1)
{
    for (var _j = _i + 1; _j < array_length(_out); _j += 1)
    {
        if (string_lower(string(_out[_j])) < string_lower(string(_out[_i])))
        {
            var _t = _out[_i]; _out[_i] = _out[_j]; _out[_j] = _t;
        }
    }
}
return _out;
