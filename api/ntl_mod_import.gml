/// ntl_mod_import(modId, only) -- **import a mod's export table into the current environment**
///
/// Difference from ntl_mod_require:
///   require -> returns the table:  local a = ntl_mod_require("x"); a.fn()
///   import  -> injects directly:   ntl_mod_import("x"); fn()
///
/// Usage (the mod's main.lua):
///   local n = ntl_mod_import("frostveil.core")
///   -- or import only the given names
///   local n = ntl_mod_import("frostveil.core", { "heal", "damage" })
var _modId = string(argument[0]);
var _only = (argument_count > 1) ? argument[1] : undefined;

var _tbl = ntl_mod_require(_modId);
if (_tbl == undefined)
{
    ntl_log("mod", "[Import] mod not found: " + _modId);
    return 0;
}

// Enumerate the export names (use table_keys, skip the internal _ntl* keys)
var _keys = ntl_lua_table_keys(_tbl);
ntl_log("mod", "[Import diagnostics] tbl=" + string(_tbl) + " isReal=" + string(is_real(_tbl)) +
        " keys=" + string(array_length(_keys)) +
        " tblSize=" + string((is_real(_tbl)) ? ds_map_size(_tbl) : -1));
var _n = 0;
for (var _i = 0; _i < array_length(_keys); _i += 1)
{
    var _k = string(_keys[_i]);

    // Whitelist filtering
    if (_only != undefined && is_array(_only))
    {
        var _hit = 0;
        for (var _j = 0; _j < array_length(_only); _j += 1)
            if (string(_only[_j]) == _k) { _hit = 1; break; }
        if (_hit == 0) continue;
    }

    var _v = ntl_lua_table_get(_tbl, _k);
    if (_v == undefined) continue;

    // Inject into the global environment
    if (variable_global_exists("ntl_lua_globals"))
        ntl_lua_table_set(global.ntl_lua_globals, _k, _v);
    _n += 1;
}
ntl_log("mod", "[Import] " + _modId + ": imported " + string(_n) + " symbols");
return _n;
