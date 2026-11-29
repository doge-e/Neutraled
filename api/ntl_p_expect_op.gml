/// ntl_p_expect_op —— legacy script (one script resource with the same name per function)
var _s = argument[0];
var _op = argument[1];
    if (ntl_p_is_op(_s, _op)) { ntl_p_next(_s); return true; }
    ntl_p_err(_s, "expected '" + _op + "'");
    return false;
