/// ntl_p_new —— legacy script (one script resource with the same name per function)
var _toks = argument[0];
    var _s = ds_map_create();
    ds_map_add(_s, "toks", _toks);
    ds_map_add(_s, "pos", 0);
    ds_map_add(_s, "err", "");
    return _s;
