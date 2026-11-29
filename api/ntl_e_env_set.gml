/// ntl_e_env_set -- legacy scripts (one same-named script resource per function)
var _env = argument[0];
var _name = argument[1];
var _val = argument[2];
    if (!is_real(_env) || !ds_exists(_env, ds_type_map)) return undefined;
    if (ds_map_exists(_env, _name)) ds_map_replace(_env, _name, _val);
    else ds_map_add(_env, _name, _val);
