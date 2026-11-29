/// ntl_lua_load(chunk, chunkname) -- compile a piece of Lua source (load / loadstring)
///
/// ★ It returns a host function name string (such as "__loaded_3"), not a hand-built function value:
///   a function value gets distorted on some paths after passing through the Lua environment (evaluation is correct but it cannot be passed back),
///   whereas returning a string is driven naturally by the existing "undefined function name -> host" mechanism.
var _src = string(argument[0]);
if (_src == "") return undefined;

var _lc = undefined;
try { _lc = ntl_lua_compile(_src); }
catch (e) { ntl_log("lua", "[load] Compile exception: " + string(e)); return undefined; }
if (_lc == undefined) return undefined;

if (ds_map_find_value(_lc, "ok") != 1)
{
    ntl_log("lua", "[load] Syntax error: " + string(ds_map_find_value(_lc, "err")));
    return undefined;
}

var _body = ds_map_find_value(_lc, "ast");
if (_body == undefined || !is_array(_body)) return undefined;

var _reg = ntl_lua_chunk_reg();
global.ntl_lua_chunk_seq += 1;
var _name = "__loaded_" + string(global.ntl_lua_chunk_seq);
ds_map_add(_reg, _name, _body);

ntl_log("lua", "[load] Compiled to " + _name + " (" + string(array_length(_body)) + " statements)");
return _name;