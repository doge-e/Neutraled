/// ntl_live_reload -- legacy scripts (one same-named script resource per function)
    if (!variable_global_exists("ntl_live_mods")) { ntl_live_init(); return 1; }
    var _mods = global.ntl_live_mods;
    var _n = ds_list_size(_mods);
    for (var _i = 0; _i < _n; _i += 1)
    {
        var _entry = ds_list_find_value(_mods, _i);
        ds_map_destroy(ds_map_find_value(_entry, "hooks"));
        ds_map_destroy(ds_map_find_value(_entry, "cache"));
        ds_map_destroy(ds_map_find_value(_entry, "astcache"));
        ds_map_destroy(ds_map_find_value(_entry, "env"));
        ds_map_destroy(_entry);
    }
    ds_list_destroy(_mods);
    // Also clear the path + mtime compile cache of hook scripts (so a hot reload does not keep running the old AST)
    if (variable_global_exists("ntl_lua_fastcache")) { ds_map_destroy(global.ntl_lua_fastcache); global.ntl_lua_fastcache = ds_map_create(); }
    // After rebuilding the whole table, ntl_live_emit must re-sort by dependency again (that flag used to be only set to 1 and never reset)
    global.ntl_live_sorted = 0;
    ntl_live_init();
    return ds_list_size(global.ntl_live_mods);
