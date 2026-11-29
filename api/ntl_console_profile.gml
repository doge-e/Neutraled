/// ntl_console_profile() -- show run-time performance stats (find out who is slowing the game down)
ntl_console_log(ntl_t("perf.head"));

// Lua compile cache
var _cs = ntl_lua_cache_stats();
ntl_console_log(ntl_ts("perf.lua_cache", [string(_cs.hit), string(_cs.miss), string(_cs.rate)]));

// frame rate
ntl_console_log(ntl_ts("info.fps_real", [string(round(fps)), string(round(fps_real))]));
ntl_console_log(ntl_ts("perf.frames", [string(global.ntl_frames)]));

// objects and drawing
if (variable_global_exists("ntl_obj_count")) ntl_console_log(ntl_ts("perf.kr_objs", [string(global.ntl_obj_count)]));
ntl_console_log(ntl_ts("perf.inst_total", [string(instance_count)]));

// hook count
if (variable_global_exists("ntl_hooks"))
{
    var _hk = ntl_dsmap_keys(global.ntl_hooks);
    var _total = 0;
    for (var _i = 0; _i < array_length(_hk); _i += 1)
    {
        var _l = ds_map_find_value(global.ntl_hooks, _hk[_i]);
        if (is_real(_l)) _total += ds_list_size(_l);
    }
    ntl_console_log(ntl_ts("perf.hooks_fn", [string(_total), string(array_length(_hk))]));
}
if (variable_global_exists("ntl_bh_map"))
    ntl_console_log(ntl_ts("perf.hooks_bh", [string(ds_map_size(global.ntl_bh_map))]));
if (variable_global_exists("ntl_oev") && ds_map_size(global.ntl_oev) > 0)
    ntl_console_log(ntl_ts("perf.hooks_oev", [string(ds_map_size(global.ntl_oev))]));
if (variable_global_exists("ntl_mod_reg"))
    ntl_console_log(ntl_ts("perf.mods_reg", [string(ds_map_size(global.ntl_mod_reg))]));

// map
if (variable_global_exists("ntl_test_map"))
{
    var _mp = global.ntl_test_map;
    if (is_real(_mp))
        ntl_console_log(ntl_ts("perf.map", [string(ds_map_find_value(_mp, "id")), string(ds_map_find_value(_mp, "width")), string(ds_map_find_value(_mp, "height"))]));
}

// memory / texture stats: ★ the two lines below used to be
//     ntl_t(texture_debug_size_get ? "perf.tex_ok" : "perf.tex_unknown")
//     sprite_get_number(global.ntl_test_map != undefined ? 0 : 0)
//   both error at run time in the release build, and try/catch **cannot catch it** (variable name resolution fails before the try is entered):
//     1) reading the function name as a variable -> "Variable obj_ntl_core.texture_debug_size_get(...) not set before reading it."
//     2) unconditionally reading global.ntl_test_map when undefined -> "global variable name 'ntl_test_map' index not set before reading it."
//   Measured: these two made every session spam 4 error lines into dr-api.log (found during r13 hardware verification). GM's texture stats exist only in
//   the debug build, so Neutraled honestly reports nothing when it cannot count them -- the instance, hook and object counts above are already reported.

ntl_console_log(ntl_t("perf.end"));
return 0;
