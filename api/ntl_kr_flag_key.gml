/// ntl_kr_flag_key(args) —— extract the flag key from an argument list
/// skips table arguments (the self of a method call or a config object) and returns the first string or number
var _args = argument[0];
var _n = array_length(_args);
for (var _i = 0; _i < _n; _i += 1)
{
    var _v = _args[_i];
    if (is_string(_v)) return _v;
    if (is_real(_v))
    {
        if (ntl_lua_is_table(_v) == 0 && ntl_lua_is_fn(_v) == 0) return _v;
    }
}
return undefined;
