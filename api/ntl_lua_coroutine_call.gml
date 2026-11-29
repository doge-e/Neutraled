/// ntl_lua_coroutine_call(args) -- array-form wrapper for coroutine calls
/// args[0] = operation name (create/resume/...), args[1..] = actual arguments
var _args = argument[0];
var _n = array_length(_args);
var _op = (_n > 0) ? string(_args[0]) : "";
var _a1 = (_n > 1) ? _args[1] : undefined;
var _a2 = (_n > 2) ? _args[2] : undefined;
var _a3 = (_n > 3) ? _args[3] : undefined;
return ntl_lua_coroutine(_op, _a1, _a2, _a3);