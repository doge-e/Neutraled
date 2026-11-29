/// ntl_modmenu_open() -- open the Mod settings panel: switch into the game's own submenu id 51
/// ★ The panel is not a self-drawn overlay but a page in the game's submenu system
///   (reference implementation: submenu 50 "MOD SETTINGS" in mods/deltarune_60_fps):
///   draw = ntl_modmenu_page_draw(xx, yy) injected into obj_darkcontroller's Draw
///   input = ntl_modmenu_page_step() injected into obj_darkcontroller's Step
///   => coordinates, font (mainbig), heart, scrollbar and key buffering all reuse the game's own machinery.
/// submenu id choice: vanilla uses 1-7 / 10-14 / 20-22 / 30-36 and 60fps uses 50 => we take 51.
if (!variable_global_exists("submenucoord")) global.submenucoord = array_create(64, 0);
global.submenu = 51;
global.submenucoord[51] = 0;      // main list cursor
global.submenucoord[52] = 0;      // chapter list cursor
global.submenucoord[53] = 0;      // language list cursor
global.submenucoord[54] = 0;      // mod list cursor
global.ntl_modmenu_open = 1;
global.ntl_modmenu_view = "main";
global.ntl_modmenu_msg = "";
global.ntl_modmenu_msg_frames = 0;
global.ntl_modmenu_exit = 0;
global.ntl_modmenu_mods = ntl_modmenu_mods();
global.ntl_modmenu_modcount_cache = array_length(global.ntl_modmenu_mods);
// The loaded list is re-read every time the panel opens (after a redeploy the new number shows without a restart)
global.ntl_modmenu_loaded_cache = undefined;
global.ntl_modmenu_loaded_count_cache = -2;
// The directory name -> loaded matching must be recomputed too (if mods.json changed, the matching changes)
if (variable_global_exists("ntl_modmenu_modinfo_cache") && !is_undefined(global.ntl_modmenu_modinfo_cache)) ds_map_destroy(global.ntl_modmenu_modinfo_cache);
global.ntl_modmenu_modinfo_cache = ds_map_create();
// Row list cache (group headers / loaded marks are in it)
global.ntl_modmenu_rows_cache = undefined;
ntl_log("menu", "[menu] Opening Mod settings panel (submenu=" + string(global.submenu) +
    " coord30=" + string(global.submenucoord[30]) + ")");
var _ld = ntl_modmenu_loaded_count();
ntl_log("modmenu", "[Panel] Opened (submenu 51, loaded " + string(_ld >= 0 ? _ld : -1) +
    " / installed " + string(array_length(global.ntl_modmenu_mods)) + " mods)");
return 1;
