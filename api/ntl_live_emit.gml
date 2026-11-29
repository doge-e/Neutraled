/// ntl_live_emit -- old-style script (one same-named script resource per function)
var _event = argument[0];
var _arg = argument[1];
global.ntl_ctx_event = _event;   // Error location: the current event name (on_frame / on_draw ...)
    if (!variable_global_exists("ntl_live_mods")) return 0;
    if (!variable_global_exists("ntl_live_enabled")) return 0;
    if (global.ntl_live_enabled != 1) return 0;

    // ★ Before the first on_init broadcast, reorder loading by dependency (mod interop requires dependencies to run first)
    if (_event == "on_init" && !variable_global_exists("ntl_live_sorted"))
    {
        global.ntl_live_sorted = 1;
        try { ntl_live_sort_by_deps(); } catch (e) { ntl_log("live", "[ntl] ntl_live_emit.gml:13 ntl_live_sort_by_deps failed: " + string(e)); }
    }

    var _mods = global.ntl_live_mods;
    var _n = ds_list_size(_mods);
    var _ran = 0;

    for (var _i = 0; _i < _n; _i += 1)
    {
        var _entry = ds_list_find_value(_mods, _i);
        var _hooks = ds_map_find_value(_entry, "hooks");
        if (!is_real(_hooks) || !ds_exists(_hooks, ds_type_map)) continue;
        if (!ds_map_exists(_hooks, _event)) continue;

        var _file = ds_map_find_value(_hooks, _event);
        var _path = ds_map_find_value(_entry, "dir") + _file;

        // source read (first time only) + AST cache (avoids re-parsing every frame)
        var _srcCache = ds_map_find_value(_entry, "cache");
        var _astCache = ds_map_find_value(_entry, "astcache");
        if (!is_real(_srcCache) || !ds_exists(_srcCache, ds_type_map)) continue;
        var _src = "";
        if (ds_map_exists(_srcCache, _path)) _src = ds_map_find_value(_srcCache, _path);
        else
        {
            if (!file_exists(_path)) { ntl_log("live", "[Warning] script missing: " + _path); continue; }
            _src = ntl_live_file_read(_path);
            ds_map_add(_srcCache, _path, _src);
        }
        // Debug instrumentation (enabled when global.ntl_live_debug = 1)
        var _dbg = 0;
        if (variable_global_exists("ntl_live_debug") && global.ntl_live_debug == 1) _dbg = 1;
        if (_dbg == 1) ntl_log("live", "  > " + _event + " -> " + _file + " (" + string(string_length(_src)) + " chars)");
        var _env = ds_map_find_value(_entry, "env");
        // event arguments are stored in the environment; scripts can read them as arg
        ntl_e_env_set(_env, "arg", _arg);
        ntl_e_env_set(_env, "mod_name", ds_map_find_value(_entry, "name"));
        // current mod directory (Lua's require uses it for module search)
        global.ntl_lua_mod_dir = ds_map_find_value(_entry, "dir");
        ntl_e_env_set(_env, "__mod_dir", global.ntl_lua_mod_dir);
        // ★ Dedicated variable: the mod id currently executing (used by interop APIs such as ntl_mod_export)
        //   ntl_ctx_module is not used because it gets rewritten in many places and is unreliable
        global.ntl_current_mod = string(ds_map_find_value(_entry, "name"));
        global.ntl_ctx_module = global.ntl_current_mod;
        var _ast = ntl_live_compile(_path, _src, _astCache);
        var _ok = false;
        var _isLua = (string_length(_path) >= 4 &&
                      string_lower(string_copy(_path, string_length(_path) - 3, 4)) == ".lua");
        if (_ast != undefined)
        {
            var _lbl = ds_map_find_value(_entry, "name") + "/" + _file;
            // ★ F4: record each mod's time cost (for the profile ranking)
            var _t0 = current_time;
            if (_isLua)
            {
                _ok = ntl_live_run_lua(_ast, _env, _lbl, _arg);
            }
            else _ok = ntl_live_run_ast(_ast, _env, _lbl);
            var _dt = current_time - _t0;
            try { ntl_perf_record(string(ds_map_find_value(_entry, "name")), _dt); } catch (e) { ntl_log("live", "[ntl] ntl_live_emit.gml:72 ntl_perf_record failed: " + string(e)); }
        }
        if (_ok) _ran += 1;
        if (_dbg == 1 || !_ok)
        {
            if (_ok) ntl_log("live", "    result=OK");
            else ntl_log("live", "    result=FAIL");
        }
    }
    return _ran;
