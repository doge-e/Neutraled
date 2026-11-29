/// ntl_lua_p_pow(s) -- ^ is right-associative and binds tighter than unary operators
var _s = argument[0];
var _e = ntl_lua_p_simple(_s);
if (ntl_lua_p_is(_s, "^"))
{
    ntl_lua_p_next(_s);
    var _n = ntl_lua_p_node("binop");
    ds_map_add(_n, "op", "^");
    ds_map_add(_n, "l", _e);
    ds_map_add(_n, "r", ntl_lua_p_unary(_s));   // the right side may hold another unary/power expression
    return _n;
}
return _e;
