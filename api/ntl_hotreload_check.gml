/// ntl_hotreload_check() - detect the reload.flag written by the IDE and trigger a hot reload of live scripts
/// Lets a developer edit a script in the IDE → save → take effect in the game immediately (no game restart needed)
if (!variable_global_exists("ntl_hot_counter")) global.ntl_hot_counter = 0;
global.ntl_hot_counter += 1;
if (global.ntl_hot_counter < 60) return 0;      // Check once per second
global.ntl_hot_counter = 0;

var _flag = program_directory + "Neutraled/reload.flag";
if (!file_exists(_flag)) return 0;

// Delete the flag (to avoid repeated triggering)
try { file_delete(_flag); } catch (e) { ntl_log("hot", "[ntl] ntl_hotreload_check.gml:12 failed to delete reload.flag: " + string(e)); }

ntl_log("hot", "Hot reload requested -> reloading live scripts");
var _n = ntl_live_reload();
ntl_log("hot", "Hot reload complete: " + string(_n) + " live mods");
return 1;
