/// ntl_p_and -- legacy scripts (one same-named script resource per function)
var _s = argument[0];
    var _l = ntl_p_cmp(_s);
    while (ntl_p_is_op(_s, "&&"))
    {
        ntl_p_next(_s);
        var _n = ntl_p_node("bin");
        ds_map_add(_n, "op", "&&");
        ds_map_add(_n, "l", _l);
        ds_map_add(_n, "r", ntl_p_cmp(_s));
        _l = _n;
    }
    return _l;
