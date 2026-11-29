/// ntl_p_while —— legacy script (one script resource with the same name per function)
var _s = argument[0];
    ntl_p_next(_s);   // while
    ntl_p_expect_op(_s, "(");
    var _n = ntl_p_node("while");
    ds_map_add(_n, "cond", ntl_p_expr(_s));
    ntl_p_expect_op(_s, ")");
    ds_map_add(_n, "body", ntl_p_statement(_s));
    return _n;
