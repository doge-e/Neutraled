/// ntl_lua_index_set(t, k, v) - assignment honouring __newindex
var _t = argument[0];
var _k = argument[1];
var _v = argument[2];
if (_t == undefined || !is_real(_t)) return _v;
var _dk = ntl_lua_key(_k);
if (ds_map_exists(_t, _dk)) { ds_map_replace(_t, _dk, _v); return _v; }
// Only go through __newindex when the key does not exist
var _ni = ntl_lua_metamethod(_t, "__newindex");
if (_ni != undefined)
{
    if (is_real(_ni)) { ntl_lua_table_set(_ni, _k, _v); return _v; }
    ntl_lua_call(_ni, [_t, _k, _v]);
    return _v;
}
// No metamethod → write directly (and maintain the array boundary)
return ntl_lua_table_set(_t, _k, _v);
