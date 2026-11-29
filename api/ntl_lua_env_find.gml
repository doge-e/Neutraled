/// ntl_lua_env_find(env, name) -- look up and fetch the value in one chain walk
///
/// Optimization history:
///   1) callers used to do env_has + env_get, walking the scope chain twice
///   2) this layer now also no longer uses ds_map_exists + ds_map_find_value (two hash lookups),
///      but only one ds_map_find_value call:
///        - key exists and the value is not nil -> return [1, value]
///        - key does not exist              -> returns undefined -> [0, undefined]
///        - key exists but the value is nil -> returns undefined -> treated as "does not exist"
///      In Lua semantics nil equals "does not exist", so merging the third case is safe.
///
/// Returns [found(0/1), value]
var _e = argument[0];
var _n = string(argument[1]);
var _guard = 0;
while (_e != undefined && is_real(_e) && ds_exists(_e, ds_type_map) && _guard < 64)
{
    var _v = ds_map_find_value(_e, _n);
    if (_v != undefined) return [1, _v];
    _e = ds_map_find_value(_e, "_ntlp");
    _guard += 1;
}
return [0, undefined];
