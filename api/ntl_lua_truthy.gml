/// ntl_lua_truthy(v) -- Lua truthiness test (only nil and false are falsy)
var _v = argument[0];
if (_v == undefined) return 0;
if (_v == false) return 0;
return 1;
