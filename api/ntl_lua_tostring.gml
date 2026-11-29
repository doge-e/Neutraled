/// ntl_lua_tostring(v) -- Lua-style stringification
/// Note: in GML 1 == true is true, so tables/functions must be checked before real
var _v = argument[0];
if (_v == undefined) return "nil";
if (is_real(_v))
{
    if (ntl_lua_is_fn(_v)) return "function";
    if (ntl_lua_is_table(_v)) return "table";            // Lua table (precisely determined via the registry)
    if (_v == floor(_v) && abs(_v) < power(10, 15)) return string(round(_v));
    var _s = string_format(_v, 0, 8);
    while (string_length(_s) > 0 && string_copy(_s, string_length(_s), 1) == "0")
        _s = string_delete(_s, string_length(_s), 1);
    if (string_length(_s) > 0 && string_copy(_s, string_length(_s), 1) == ".")
        _s = string_delete(_s, string_length(_s), 1);
    return _s;
}
if (is_bool(_v))
{
    if (_v) return "true";
    return "false";
}
if (is_string(_v)) return _v;
return "table";
