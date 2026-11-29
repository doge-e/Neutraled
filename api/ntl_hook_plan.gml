/// ntl_hook_plan(scriptName) - build the hook execution plan for one function
///
/// ★ Conflicts are resolved automatically: when several mods hook the same function it is no longer "who overrides whom",
///   but **chained execution in declaration order** (pre → post), without interfering with each other.
///
/// Returns: an array, each item a ds_map { mod, mode, handler, order }
///
/// mode semantics:
///   pre      - runs before the original function (can change arguments)
///   post     - runs after the original function (can change the return value)
///   override - exclusive (only it runs; with an override the other pre/post hooks still run but the original function does not)
if (!variable_global_exists("ntl_hooks")) return [];
var _name = string(argument[0]);
if (!ds_map_exists(global.ntl_hooks, _name)) return [];

var _list = ds_map_find_value(global.ntl_hooks, _name);
var _out = [];
var _n = ds_list_size(_list);
for (var _i = 0; _i < _n; _i += 1)
{
    var _h = ds_list_find_value(_list, _i);
    // ★ The elements of a function hook slot are ds_maps (api/ntl_hook_init.gml:68 uses ds_map_create);
    //   event subscription slots hold script indices (real) → only ds_maps are accepted here, otherwise a script index would be used as a map
    if (!is_real(_h) || !ds_exists(_h, ds_type_map) || !ds_map_exists(_h, "mode")) continue;
    var _rec = ds_map_create();
    ds_map_add(_rec, "mod", ds_map_find_value(_h, "mod"));
    ds_map_add(_rec, "mode", ds_map_find_value(_h, "mode"));
    ds_map_add(_rec, "handler", ds_map_find_value(_h, "handler"));
    ds_map_add(_rec, "order", _i);
    array_push(_out, _rec);
}

// Sort order: pre first, post next, override last (but flagged so the original function does not run)
// Simple stable sort (by mode weight)
var _w = function(_m) {
    if (_m == "pre") return 0;
    if (_m == "post") return 2;
    if (_m == "override") return 1;
    return 3;
};
for (var _a = 1; _a < array_length(_out); _a += 1)
{
    var _cur = _out[_a]; var _b = _a - 1;
    while (_b >= 0 && _w(ds_map_find_value(_out[_b], "mode")) > _w(ds_map_find_value(_cur, "mode")))
    { _out[_b + 1] = _out[_b]; _b -= 1; }
    _out[_b + 1] = _cur;
}
return _out;
