// ============================================================
// Neutraled bootstrap -- the builder prepends it to the very front of obj_initializer2 Create
// duties: defensive global init -> run time state -> controller creation -> mod manifest -> entry points
// constraints: legacy script; every function is its own same-name script resource; struct/constructor are forbidden
// ============================================================

// --- paths and version (the builder may replace the placeholders) ---
global.ntl_log_path = "Neutraled/dr-api.log";
// ★ GM does not create directories: once a directory is missing, file_text_open_append **fails silently**,
//   and the whole session writes nothing (hit this in practice: after %LOCALAPPDATA%\DELTARUNE\Neutraled\ was wiped,
//   the game ran fine but produced no log at all, and it took a long time to diagnose). So make sure the directory exists first.
ntl_ensure_dir(global.ntl_log_path);
global.ntl_version = "1.1.0";
global.ntl_live_api = "1.2.0";

// every function of the run time script interpreter is its own same-name script resource (a UTMT compiler requirement), no preloading needed.

// --- critical global safe init (prevents crashes when the mod base reads undefined variables early) ---
if (!variable_global_exists("plot")) global.plot = 0;
if (!variable_global_exists("fighting")) global.fighting = 0;
if (!variable_global_exists("truename")) global.truename = "";
if (!variable_global_exists("time")) global.time = 0;
if (!variable_global_exists("chapter")) global.chapter = 4;
if (!variable_global_exists("gold")) global.gold = 0;
if (!variable_global_exists("xp")) global.xp = 0;
if (!variable_global_exists("lv")) global.lv = 1;
if (!variable_global_exists("encounterno")) global.encounterno = 0;
if (!variable_global_exists("specialbattle")) global.specialbattle = 0;
if (!variable_global_exists("ambush")) global.ambush = 0;
if (!variable_global_exists("tension")) global.tension = 0;
if (!variable_global_exists("charselect")) global.charselect = 0;
if (!variable_global_exists("lang")) global.lang = "en";
if (!variable_global_exists("is_console")) global.is_console = false;
if (!variable_global_exists("names")) global.names = 0;

// --- language system safe init ---
if (!variable_global_exists("lang_map")) global.lang_map = ds_map_create();
if (!variable_global_exists("lang_missing_map")) global.lang_missing_map = ds_map_create();
if (!variable_global_exists("font_map")) global.font_map = ds_map_create();
if (!variable_global_exists("chemg_sprite_map")) global.chemg_sprite_map = ds_map_create();
if (!variable_global_exists("chemg_sound_map")) global.chemg_sound_map = ds_map_create();
if (!variable_global_exists("chemg_font")) global.chemg_font = -1;
if (!variable_global_exists("chemg_last_get_font")) global.chemg_last_get_font = -1;

// font_map prefill (real font resources only; the actual language init rebuilds and overwrites it later)
if (ds_map_size(global.font_map) <= 0)
{
    var _fm = asset_get_index("fnt_main");
    var _fb = asset_get_index("fnt_mainbig");
    if (_fm != -1) ds_map_add(global.font_map, "main", _fm);
    if (_fb != -1) ds_map_add(global.font_map, "mainbig", _fb);
}

// --- Neutraled run time state ---
if (!variable_global_exists("ntl_hooks")) global.ntl_hooks = ds_map_create();
if (!variable_global_exists("ntl_mods")) global.ntl_mods = ds_list_create();
if (!variable_global_exists("ntl_mod_ids")) global.ntl_mod_ids = ds_map_create();
if (!variable_global_exists("ntl_lang_overrides")) global.ntl_lang_overrides = ds_map_create();
if (!variable_global_exists("ntl_frames")) global.ntl_frames = 0;
if (!variable_global_exists("ntl_ready")) global.ntl_ready = false;
if (!variable_global_exists("ntl_console_open")) global.ntl_console_open = false;
if (!variable_global_exists("ntl_room_last")) global.ntl_room_last = room;
if (!variable_global_exists("ntl_fighting_last")) global.ntl_fighting_last = 0;

ntl_log("core", "Neutraled API v" + global.ntl_version + " init (room=" + string(room) + ")");

// one-shot diagnostic: the read/parse path of Neutraled/mods.json in this build (user report: "shows 0 mods loaded")
//   it only writes one log line and does not affect logic; it can be removed once the cause is known (1.0.1).
try { ntl_json_diag(); } catch (e) { ntl_log("jdiag", "[jdiag] diagnostics script threw (ignored)"); }

// ★ fix for the user's main complaint (2026-10-03 "entering the kristal chapter without a save must not prompt, it should auto-repair and continue"):
//   probe the run time directory at startup: if <gameRoot>\Neutraled\saves\<save area name> is missing (the %LOCALAPPDATA%
//   save junction is dangling), immediately recreate the target directory by absolute path, then restore saves / config.json / dr-api.log as well.
//   all of it is silent -- no prompt when the repair fails; the pending retry when an external chapter starts (api/ntl_rt_stash.gml) is the fallback.
try { ntl_rt_dir(); } catch (e_rt) { ntl_log("rt", "[rt] runtime dir pre-probe threw (ignored): " + string(e_rt)); }

// --- create the resident controller ---
var _core = asset_get_index("obj_ntl_core");
if (_core != -1)
{
    if (!instance_exists(_core))
    {
        instance_create(0, 0, _core);
        ntl_log("core", "controller created");
    }
}
else
{
    ntl_log("core", "ERROR: obj_ntl_core missing");
}

// --- mod manifest (the builder inlines the registration calls at deploy time) ---
//__NTL_MANIFEST__

// ★ F5 wires up ntl_mod_data_load: restores Neutraled/mods-shared.json (the copy written by ntl_mod_data_save).
//   must run before ntl_run_mods() -- mods need to read the shared data already in on_init.
try { ntl_mod_data_load(); }
catch (e) { ntl_log("mod", "[Shared data] Restore failed: " + string(e)); }

// --- run the mod entry points ---
ntl_run_mods();

// --- config (config.json) ---
ntl_config_load();
global.ntl_autoskip_frame = 0;
global.ntl_autoskip_done = 0;
global.ntl_skip_frame = 0;
global.ntl_skip_room = -1;

// --- namespaces (interface map of dependent mods) -- must come before the live scripts load ---
ntl_ns_load();

// --- function hooks (scripts wrapped at compile time call ntl_hook_run) ---
ntl_hook_init();

// --- performance benchmark (writes the [perf] log, to compare native GML cost against the Lua interpreter) ---
if (file_exists(program_directory + "Neutraled/perf.flag"))
{
    try { ntl_perf_test(); } catch (e) { ntl_log("perf", "Benchmark failed: " + string(e)); }
}

// --- custom dialogue portraits (before live: an error thrown by live's on_init would take the rest of live_init with it) ---
try { ntl_face_scan(); }
catch (e_face) { ntl_log("res", "[Face] Scan failed: " + string(e_face)); }

// --- run time mods (live directory: editing a file takes effect immediately, no data.win redeploy needed) ---
ntl_live_init();

// --- chapter registry (used by the top-level chapter screen) ---
ntl_root_data();

// --- init finished event ---
ntl_emit("on_dr_init", []);
return 0;