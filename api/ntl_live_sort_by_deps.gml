/// ntl_live_sort_by_deps() -- reorder the load order according to the dependencies between mods
///
/// Purpose: **mod interop** requires the depended-on mod to be initialised first.
///       For example InteropB depends on InteropA, so A's on_init must run first (A exports its API first).
///
/// Algorithm: a simple topological sort (ids declared in dependencies must come before the mod itself)
///       - read dependencies from mod.json in each mod directory
///       - mods not in the dependency graph keep their original relative order (stable)
///       - on a cycle, keep the original order and log it (do not block)
if (!variable_global_exists("ntl_live_mods")) return 0;
var _mods = global.ntl_live_mods;
var _n = ds_list_size(_mods);
if (_n <= 1) return _n;

// 1) collect each mod's id and dependencies
var _ids = [];
var _deps = [];
for (var _i = 0; _i < _n; _i += 1)
{
    var _e = ds_list_find_value(_mods, _i);
    var _id = string(ds_map_find_value(_e, "name"));
    array_push(_ids, _id);
    var _dlist = [];
    var _dj = ds_map_find_value(_e, "dir") + "mod.json";
    if (file_exists(_dj))
    {
        try
        {
            var _mj = json_parse(ntl_live_file_read(_dj));
            if (variable_struct_exists(_mj, "dependencies"))
            {
                var _dp = variable_struct_get(_mj, "dependencies");
                if (is_array(_dp))
                {
                    for (var _k = 0; _k < array_length(_dp); _k += 1)
                    {
                        var _spec = string(_dp[_k]);
                        // supports both "id" and "id >= 1.0.0" forms
                        var _sp = string_pos(" ", _spec);
                        if (_sp > 0) _spec = string_copy(_spec, 1, _sp - 1);
                        array_push(_dlist, _spec);
                    }
                }
            }
        }
        catch (e) { ntl_log("live", "[ntl] ntl_live_sort_by_deps.gml:46 failed to parse mod.json dependencies: " + string(e)); }
    }
    array_push(_deps, _dlist);
}

// 2) topological sort (stable: keep the original order on ties)
var _out = [];
var _done = [];
for (var _i = 0; _i < _n; _i += 1) array_push(_done, 0);

var _progress = 1;
var _guard = 0;
while (_progress == 1 && _guard < _n + 5)
{
    _guard += 1;
    _progress = 0;
    for (var _i = 0; _i < _n; _i += 1)
    {
        if (_done[_i] == 1) continue;
        // check whether all of its dependencies are done
        var _ok = 1;
        var _myDeps = _deps[_i];
        for (var _d = 0; _d < array_length(_myDeps); _d += 1)
        {
            var _want = _myDeps[_d];
            // find the dependency's position in the list
            for (var _j = 0; _j < _n; _j += 1)
            {
                if (_ids[_j] != _want) continue;
                if (_done[_j] != 1 && _j != _i) { _ok = 0; }
                break;
            }
            if (_ok == 0) break;
        }
        if (_ok == 1)
        {
            _done[_i] = 1;
            array_push(_out, ds_list_find_value(_mods, _i));
            _progress = 1;
        }
    }
}

// 3) append the rest (those in a cycle) in their original order
for (var _i = 0; _i < _n; _i += 1)
{
    if (_done[_i] == 0) array_push(_out, ds_list_find_value(_mods, _i));
}

// 4) write back
ds_list_clear(_mods);
for (var _i = 0; _i < array_length(_out); _i += 1) ds_list_add(_mods, _out[_i]);

ntl_log("live", "[Dependency order] load order adjusted by dependencies (" + string(_n) + " mods)");
return _n;
