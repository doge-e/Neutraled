/// ntl_lua_require(name) -- Lua module loading (the host implementation of require)
///   lookup order: <mod_dir>/lib/<name>.lua → <mod_dir>/lib/<name>/init.lua
///             → <mod_dir>/<name>.lua → <mod_dir>/scripts/<name>.lua
///             → <mod_dir>/libraries/** (recursive)
///             → <game root>/Kristal-main/<name>.lua (Kristal engine source)
///   results are cached in global.ntl_lua_modules (the same module runs only once)
var _name = string(argument[0]);
var _dot = string_replace_all(_name, ".", "/");

var _modDir = "";
if (variable_global_exists("ntl_lua_mod_dir")) _modDir = global.ntl_lua_mod_dir;

if (!variable_global_exists("ntl_lua_modules")) global.ntl_lua_modules = ds_map_create();
var _cacheKey = _modDir + "|" + _name;
if (ds_map_exists(global.ntl_lua_modules, _cacheKey))
    return ds_map_find_value(global.ntl_lua_modules, _cacheKey);

var _cands = [];
if (_modDir != "")
{
    array_push(_cands, _modDir + "lib/" + _dot + ".lua");
    array_push(_cands, _modDir + "lib/" + _dot + "/init.lua");
    array_push(_cands, _modDir + _dot + ".lua");
    array_push(_cands, _modDir + "scripts/" + _dot + ".lua");
}
array_push(_cands, program_directory + "Kristal-main/" + _dot + ".lua");
array_push(_cands, program_directory + "Kristal-main/src/" + _dot + ".lua");
array_push(_cands, program_directory + "Kristal-main/lib/" + _dot + ".lua");

var _found = "";
for (var _i = 0; _i < array_length(_cands); _i += 1)
{
    if (file_exists(_cands[_i])) { _found = _cands[_i]; break; }
}

// the mod's libraries directory (recursive lookup)
if (_found == "" && _modDir != "")
{
    var _libDir = _modDir + "libraries/";
    if (directory_exists(_libDir))
    {
        var _stack = [_libDir];
        var _guard = 0;
        while (array_length(_stack) > 0 && _guard < 200 && _found == "")
        {
            _guard += 1;
            var _cur = _stack[0];
            array_delete(_stack, 0, 1);
            var _fn = file_find_first(_cur + "/*", fa_directory);
            while (_fn != "" && _fn != -1)
            {
                if (_fn != "." && _fn != "..") array_push(_stack, _cur + "/" + _fn + "/");
                _fn = file_find_next();
            }
            file_find_close();
            var _ff = file_find_first(_cur + "/*.lua", 0);
            while (_ff != "" && _ff != -1)
            {
                if (string_pos(_dot, _ff) > 0) { _found = _cur + "/" + _ff; break; }
                _ff = file_find_next();
            }
            file_find_close();
        }
    }
}

if (_found == "")
{
    ntl_log("lua", "[require] module not found: " + _name);
    return undefined;
}

// run the module (isolated environment, captures the top-level return value)
var _prevDir = global.ntl_lua_mod_dir;
var _src = ntl_live_file_read(_found);
var _c = ntl_lua_compile(_src);
var _result = undefined;

if (ds_map_find_value(_c, "ok") == 1)
{
    var _env = ntl_lua_env_new(global.ntl_lua_globals);

    // the module's directory (find the last path separator by hand; get_filename is unreliable with mixed slashes)
    var _sep = 0;
    for (var _ci = string_length(_found); _ci >= 1; _ci -= 1)
    {
        var _cc = string_char_at(_found, _ci);
        if (_cc == "/" || _cc == chr(92)) { _sep = _ci; break; }
    }
    var _dirOnly = (_sep > 0) ? string_copy(_found, 1, _sep) : _found;
    ntl_lua_env_declare(_env, "__mod_dir", _dirOnly);
    ntl_lua_env_declare(_env, "__mod_path", _found);

    var _r = ntl_lua_ev_block(_env, ds_map_find_value(_c, "ast"));
    if (ntl_lua_is_ctrl(_r))
    {
        var _vals = ds_map_find_value(_r, "vals");
        if (array_length(_vals) > 0) _result = _vals[0];
    }
    else _result = _r;

    if (global.ntl_lua_err != "")
    {
        ntl_log("lua", "[require] module runtime error " + _found + ": " + global.ntl_lua_err);
        global.ntl_lua_err = "";
    }
}
else
{
    ntl_log("lua", "[require] module syntax error " + _found + ": " + string(ds_map_find_value(_c, "err")));
}
ds_map_destroy(_c);
global.ntl_lua_mod_dir = _prevDir;

if (_result == undefined) _result = true;
ds_map_add(global.ntl_lua_modules, _cacheKey, _result);
return _result;
