/// ntl_lua_table_keys(t) -- return all keys of a table (GML array, internal keys skipped)
///
/// ★ Key point: ntl_lua_key prefixes keys with their type (string "s", number "n", boolean "b"),
///   here they must be **restored to a form the Lua layer can use directly**, otherwise table_get adds another prefix.
var _t = argument[0];
var _out = [];
if (_t == undefined || !is_real(_t)) return _out;

try
{
    var _all = ntl_dsmap_keys(_t);
    for (var _i = 0; _i < array_length(_all); _i += 1)
    {
        var _raw = string(_all[_i]);
        // skip internal keys
        if (string_copy(_raw, 1, 4) == "_ntl") continue;

        var _c = string_copy(_raw, 1, 1);
        if (_c == "s")
        {
            // string keys: strip the "s" prefix
            array_push(_out, string_delete(_raw, 1, 1));
        }
        else if (_c == "n")
        {
            // number keys: restore to numbers
            var _num = real(string_delete(_raw, 1, 1));
            array_push(_out, _num);
        }
        else if (_raw == "b1") array_push(_out, true);
        else if (_raw == "b0") array_push(_out, false);
        else if (_raw == "nil") continue;
        else array_push(_out, _raw);   // fallback (old format)
    }
}
catch (e) { ntl_log("lua", "[ntl] ntl_lua_table_keys.gml:36 failed to iterate table keys: " + string(e)); }
return _out;
