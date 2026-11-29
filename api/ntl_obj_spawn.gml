/// ntl_obj_spawn(classPath, x, y, opts) -- instantiate a Kristal object
///   classPath: Lua require path (e.g. mods.xxx.scripts.objects.Foo)
///   x, y: initial position
///   opts: ds_map (optional, written into the instance fields)
/// returns the instance ds_map (with class/inst/x/y/vx/vy/visible/lua), undefined on failure
ntl_obj_init();
var _path = string(argument[0]);
var _x = (argument_count > 1) ? real(argument[1]) : 0;
var _y = (argument_count > 2) ? real(argument[2]) : 0;

// load the class (through Lua require)
var _r = ntl_require_lua(_path);
var _cls = ds_map_find_value(_r, "value");
ds_map_destroy(_r);
if (_cls == undefined || !is_real(_cls))
{
    ntl_log("obj", "[Error] Class load failed: " + _path);
    return undefined;
}

// instantiate (call the class's __call)
var _inst = ntl_lua_call(_cls, []);
if (_inst == undefined)
{
    ntl_log("obj", "[Error] Instantiation failed: " + _path);
    return undefined;
}

// engine-side wrapper
var _o = ds_map_create();
ds_map_add(_o, "class", _path);
ds_map_add(_o, "lua", _inst);
ds_map_add(_o, "x", _x);
ds_map_add(_o, "y", _y);
ds_map_add(_o, "vx", 0);
ds_map_add(_o, "vy", 0);
ds_map_add(_o, "visible", 1);
ds_map_add(_o, "active", 1);
ds_map_add(_o, "w", 20);
ds_map_add(_o, "h", 30);

// write the position back to the Lua instance
ntl_lua_index_set(_inst, "x", _x);
ntl_lua_index_set(_inst, "y", _y);

ds_list_add(global.ntl_objects, _o);
global.ntl_obj_count += 1;

ntl_log("obj", "Instantiated: " + _path + " @(" + string(_x) + "," + string(_y) + ") current " + string(global.ntl_obj_count) + " total");
return _o;
