/// ntl_lua_index_get(t, k) —— indexed read with __index
var _t = argument[0];
var _k = argument[1];
if (_t == undefined) return undefined;
if (is_real(_t))
{
    var _dk = ntl_lua_key(_k);
    if (ds_map_exists(_t, _dk)) return ds_map_find_value(_t, _dk);
}
// __index chain (max depth 16 to prevent infinite loops)
var _cur = _t;
var _guard = 0;
while (_cur != undefined && _guard < 16)
{
    var _idx = ntl_lua_metamethod(_cur, "__index");
    if (_idx == undefined) break;
    if (is_real(_idx))              // __index is a table → keep looking up
    {
        var _dk2 = ntl_lua_key(_k);
        if (ds_map_exists(_idx, _dk2)) return ds_map_find_value(_idx, _dk2);
        _cur = _idx;
    }
    else                             // __index is a function → call it
        return ntl_lua_call(_idx, [_t, _k]);
    _guard += 1;
}
return undefined;
