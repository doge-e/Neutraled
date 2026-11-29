/// ntl_lua_debug(op, ...) -- the debug library (minimal usable set)
var _op = string_lower(string(argument[0]));

// traceback(msg) -- NTL has no call stack information, so it returns the message itself
if (_op == "traceback") return (argument_count > 1) ? string(argument[1]) : "stack traceback:";

// getinfo(fn) -- returns basic information
if (_op == "getinfo")
{
    var _t = ntl_lua_table_new();
    ntl_lua_table_set(_t, "what", "Lua");
    ntl_lua_table_set(_t, "source", "=(ntl)");
    ntl_lua_table_set(_t, "short_src", "ntl");
    ntl_lua_table_set(_t, "currentline", -1);
    return _t;
}

// sethook / gethook -- empty implementation (NTL does not expose hooks)
if (_op == "sethook" || _op == "gethook") return undefined;

// getlocal / setlocal / getupvalue / setupvalue -- empty implementation
if (_op == "getlocal" || _op == "getupvalue") return undefined;
if (_op == "setlocal" || _op == "setupvalue") return undefined;

// traceback is the only one that is actually called often
return undefined;
