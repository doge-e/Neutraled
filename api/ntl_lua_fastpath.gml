/// ntl_lua_fastpath(path) -- get (and cache) the compiled result of a script
/// performance optimisation: scripts that may run every frame, such as hooks / object events,
/// cache the compiled result (AST) by file path + modification time, avoiding repeated disk reads and parsing every frame.
///
/// returns ds_map { ast, lua }; returns undefined on failure
///   ast = compiled result (Lua is an { _ntllua, ast } wrapper, NTL is the AST root)
///   lua = 1 means this is a Lua script (0 = NTL)
/// ★ 2026-11-04 fix: the call ntl_live_compile(_src, _path) had its arguments reversed and passed no cache
///   → ds_map_exists(undefined) Code Error; and global.ntl_lua_cache_hit was never initialised.
var _path = string(argument[0]);
if (!variable_global_exists("ntl_lua_fastcache")) global.ntl_lua_fastcache = ds_map_create();
if (!variable_global_exists("ntl_lua_cache_hit")) global.ntl_lua_cache_hit = 0;
if (!variable_global_exists("ntl_lua_cache_miss")) global.ntl_lua_cache_miss = 0;
var _cache = global.ntl_lua_fastcache;

// file modification time as the invalidation key
var _mtime = 0;
try { if (file_exists(_path)) _mtime = file_datetime(_path); } catch (e) { _mtime = 0; }
var _key = _path + "|" + string(_mtime);

if (ds_map_exists(_cache, _key))
{
    var _hit = ds_map_find_value(_cache, _key);
    if (ds_exists(_hit, ds_type_map))
    {
        global.ntl_lua_cache_hit += 1;
        global.ntl_last_was_lua = ds_map_find_value(_hit, "lua");
        return _hit;
    }
    ds_map_delete(_cache, _key);
}

// cache miss: read from disk + compile
var _src = ntl_live_file_read(_path);
if (_src == undefined) return undefined;
var _lc = ds_map_create();
var _ast = ntl_live_compile(_path, _src, _lc);
ds_map_destroy(_lc);
if (_ast == undefined) return undefined;

var _entry = ds_map_create();
ds_map_add(_entry, "ast", _ast);
ds_map_add(_entry, "lua", global.ntl_last_was_lua);

// cache (capped, so it cannot grow without bound)
if (ds_map_size(_cache) > 200)
{
    ds_map_clear(_cache);
    ntl_log("lua", "[Perf] compile cache cleared (over 200 entries)");
}
ds_map_add(_cache, _key, _entry);
global.ntl_lua_cache_miss += 1;
return _entry;
