/// ntl_lua_key(k) -- normalize a Lua table key into a ds_map key string (numeric and string keys do not collide)
var _k = argument[0];
if (is_string(_k)) return "s" + _k;
if (_k == undefined) return "nil";
if (_k == true) return "b1";
if (_k == false) return "b0";
return "n" + string(_k);
