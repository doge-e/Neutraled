/// ntl_lua_env_pool_get(parent, key) -- take a reusable child environment from the pool
///
/// ★ Why this is needed: the if / do branches in ntl_lua_ev_stat used to call
///   ntl_lua_env_new() (= ds_map_create()) on every execution, creating repeatedly inside loops and never freeing.
///   Measured: environment reuse brought the fornum accumulation benchmark from 2.251s down to 1.894s.
///
/// The pool key = parent environment handle + purpose tag, which guarantees:
///   - the same kind of block under the same parent reuses one child environment
///   - different parents (nested calls) do not interfere with each other
if (!variable_global_exists("ntl_lua_env_pool")) global.ntl_lua_env_pool = ds_map_create();

var _parent = argument[0];
var _key = string(argument[1]);
var _pk = string(_parent) + "|" + _key;

if (ds_map_exists(global.ntl_lua_env_pool, _pk))
{
    var _env = ds_map_find_value(global.ntl_lua_env_pool, _pk);
    if (is_real(_env) && ds_exists(_env, ds_type_map))
    {
        ds_map_clear(_env);
        ds_map_add(_env, "_ntlp", _parent);
        return _env;
    }
}

var _new = ntl_lua_env_new(_parent);
ds_map_add(global.ntl_lua_env_pool, _pk, _new);
return _new;
