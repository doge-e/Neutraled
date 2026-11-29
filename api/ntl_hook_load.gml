/// ntl_hook_load(handler, modDir, source) -- load a hook script (source cached on demand)
///  Returns a source string that can be executed; returns it directly if already cached
var _handler = string(argument[0]);
var _modDir = string(argument[1]);
var _source = (argument_count > 2) ? string(argument[2]) : "lua";

if (!variable_global_exists("ntl_hook_src")) global.ntl_hook_src = ds_map_create();
var _key = _modDir + "|" + _handler;
if (ds_map_exists(global.ntl_hook_src, _key)) return ds_map_find_value(global.ntl_hook_src, _key);

var _path = _modDir + _handler;
if (!file_exists(_path))
{
    ntl_log("hook", "[Error] hook script missing: " + _path);
    ds_map_add(global.ntl_hook_src, _key, "");
    return "";
}
var _src = ntl_live_file_read(_path);
ds_map_add(global.ntl_hook_src, _key, _src);
return _src;
