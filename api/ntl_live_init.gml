/// ntl_live_init -- initialise the live run time system  [BUILD-2026-09-21-0700]
/// 1) load the live mods from live/index.json
/// 2) load each mod's own Lua scripts from mods/ (the prerequisite for mod interop)
/// 3) run on_init
ntl_log("live", "★★★★★ LIVE-INIT-NEW-BUILD ★★★★★");
if (!variable_global_exists("ntl_live_debug")) global.ntl_live_debug = 0;
// ---------- Part 0: custom dialogue portraits (runs first, so a later live/emit error cannot stop it) ----------
try { ntl_face_scan(); }
catch (e_f) { ntl_log("res", "[Face] Scan failed: " + string(e_f)); }


// ★ F5 wiring for debug_live: config.json's debug_live used to have zero consumers -- it is now wired to global.ntl_live_debug.
//   The consumer is ntl_live_emit.gml:44: when it is 1, every event prints one line
//   "  > <event> -> <file> (N chars)" (category live)
if (variable_global_exists("ntl_cfg") && is_real(global.ntl_cfg) && ds_exists(global.ntl_cfg, ds_type_map))
{
    if (ds_map_find_value(global.ntl_cfg, "debug_live") == 1)
    {
        global.ntl_live_debug = 1;
        ntl_log("live", "[live] debug_live=1 configured -> live script debug hooks enabled");
    }
}

global.ntl_live_mods = ds_list_create();
global.ntl_live_budget = 200000;
global.ntl_live_enabled = 1;

var _dir = ntl_live_live_dir();
var _idxPath = _dir + "index.json";
var _loaded = 0;

// ---------- Part 1: the live/ directory ----------
if (file_exists(_idxPath))
{
    var _txt = ntl_live_file_read(_idxPath);
    var _j = undefined;
    try { _j = json_parse(_txt); } catch (e) { _j = undefined; }
    if (_j != undefined && variable_struct_exists(_j, "mods"))
    {
        var _names = _j.mods;
        for (var _i = 0; _i < array_length(_names); _i += 1)
        {
            var _name = string(_names[_i]);
            var _mDir = _dir + _name + "/";
            var _mPath = _mDir + "mod.json";
            if (!file_exists(_mPath)) continue;
            var _mj = undefined;
            try { _mj = json_parse(ntl_live_file_read(_mPath)); } catch (e) { continue; }
            if (_mj == undefined) continue;

            // ★ F5 wiring for ntl_api_version_check: warn when mod.json's "api_version" major version does not match
            if (variable_struct_exists(_mj, "api_version"))
                ntl_api_version_check(string(variable_struct_get(_mj, "api_version")));

            var _entry = ds_map_create();
            ds_map_add(_entry, "name", _name);
            ds_map_add(_entry, "dir", _mDir);
            ds_map_add(_entry, "env", ntl_e_new_env());
            ds_map_add(_entry, "hooks", ds_map_create());
            ds_map_add(_entry, "cache", ds_map_create());
            ds_map_add(_entry, "astcache", ds_map_create());

            if (variable_struct_exists(_mj, "scripts"))
            {
                var _scripts = _mj.scripts;
                var _keys = variable_struct_get_names(_scripts);
                for (var _k = 0; _k < array_length(_keys); _k += 1)
                    ds_map_add(ds_map_find_value(_entry, "hooks"), _keys[_k], string(variable_struct_get(_scripts, _keys[_k])));
            }
            ds_list_add(global.ntl_live_mods, _entry);
            _loaded += 1;
        }
    }
}
else ntl_log("live", "live/index.json not found (skipping live mods)");

// ---------- Part 2: the mods/ directory (the prerequisite for mod interop) ----------
// ! This used to be a **second mods/ loader**, taking the chapter number from config.auto_chapter (rather than the current process's working_directory),
//   so the root process also loaded chapter1-scoped mod scripts, while its live bridge ch_<slug>_hooks() does not exist at all in the root build
//   -> measured: it spammed [live] [error] unknown function: ch_c3a8e36c4_hooks and made fulltest-game's
//   game-chapter1 assertion (errors=0) fail (measured 2026-09-26).
//   It now always goes through ntl_mod_scripts_load(): it infers the real chapter from working_directory and is idempotent (the same directory is never loaded twice).
//   ! It must stay inside live_init: hot reload ntl_live_reload() relies on ntl_live_init() rebuilding the whole table to refresh the mods/ scripts.
var _fromMods = 0;
try { _fromMods = ntl_mod_scripts_load(); }
catch (e2) { ntl_log("live", "[Error] ntl_mod_scripts_load exception: " + string(e2)); }

ntl_log("live", "live run time: " + string(_loaded) + " (live/) + " + string(_fromMods) + " (mods/)");

// ---------- Part 3: run on_init ----------
ntl_live_emit("on_init", 0);

return _loaded + _fromMods;