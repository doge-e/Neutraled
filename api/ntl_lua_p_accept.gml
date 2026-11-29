/// ntl_lua_p_accept(s, text) —— consume it and return 1 if it matches
if (ntl_lua_p_is(argument[0], argument[1])) { ntl_lua_p_next(argument[0]); return 1; }
return 0;
