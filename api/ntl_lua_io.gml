/// ntl_lua_io(op, ...) -- minimal io library compatibility
/// Kristal occasionally uses io.write for debug output; here it maps to the log
var _op = string_lower(string(argument[0]));

if (_op == "write")
{
    // Concatenate all arguments and write them to the log
    var _s = "";
    for (var _i = 1; _i < argument_count; _i += 1)
    {
        var _v = argument[_i];
        if (_v == undefined) continue;
        _s += ntl_lua_tostring(_v);
    }
    if (string_length(_s) > 0) ntl_log("io", _s);
    return 1;
}

if (_op == "read") return undefined;   // Reading is not supported
if (_op == "open") return undefined;
if (_op == "close") return 1;
if (_op == "lines") return undefined;

return undefined;
