/// ntl_p_peek -- old-style script (one script asset per function, same name)
var _s = argument[0];
    if (!is_real(_s) || !ds_exists(_s, ds_type_map)) return undefined;
    var _toks = ds_map_find_value(_s, "toks");
    var _pos = ds_map_find_value(_s, "pos");
    if (_pos >= ds_list_size(_toks)) return ds_list_find_value(_toks, ds_list_size(_toks) - 1);
    return ds_list_find_value(_toks, _pos);
