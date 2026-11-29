/// ntl_live_compile(path, src, cache) -- compile a script to an AST and cache it
/// cache: ds_map(path -> AST). A cache hit returns straight away, avoiding a re-parse every frame.
var _path = argument[0];
var _src = argument[1];
var _cache = argument[2];

if (ds_map_exists(_cache, _path)) return ds_map_find_value(_cache, _path);

// ---- .lua files go through the Lua interpreter (returns a marker map, recognised by ntl_live_run_ast) ----
if (string_length(_path) >= 4 && string_lower(string_copy(_path, string_length(_path) - 3, 4)) == ".lua")
{
    ntl_log("lua", "[Compile] " + string(_path) + "  (" + string(string_length(_src)) + " chars)");
    var _lc = ntl_lua_compile(_src);
    var _wrap = ds_map_create();
    ds_map_add(_wrap, "_ntllua", 1);
    ds_map_add(_wrap, "ast", ds_map_find_value(_lc, "ast"));
    if (ds_map_find_value(_lc, "ok") != 1)
    {
        ntl_log("live", "[Lua syntax error] " + string(_path) + ": " + string(ds_map_find_value(_lc, "err")));
        ds_map_destroy(_lc);
        return undefined;
    }
    ds_map_destroy(_lc);
    ds_map_add(_cache, _path, _wrap);
    global.ntl_last_was_lua = 1;
    return _wrap;
}
global.ntl_last_was_lua = 0;

var _toks = ntl_tok(_src);
var _s = ntl_p_new(_toks);
var _ast = ntl_p_program(_s);
var _err = ds_map_find_value(_s, "err");
ds_list_destroy(_toks);
ds_map_destroy(_s);

if (_err != "")
{
    ntl_log("live", "[Syntax error] " + string(_path) + ": " + string(_err));
    return undefined;
}
ds_map_add(_cache, _path, _ast);
return _ast;
