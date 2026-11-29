// obj_ntl_core :: Create -- controller state initialisation
persistent = true;

global.ntl_frames = 0;
global.ntl_ready = false;
global.ntl_console_open = false;
global.ntl_console_f2_held = false;
global.ntl_console_input = "";
if (!variable_global_exists("ntl_console_lines")) global.ntl_console_lines = ds_list_create();
if (!variable_global_exists("ntl_console_cmds")) global.ntl_console_cmds = ds_map_create();
global.ntl_room_last = room;
global.ntl_fighting_last = 0;
global.ntl_turn_last = 0;

// Console state (scroll / history / completion)
if (!variable_global_exists("ntl_console_scroll")) global.ntl_console_scroll = 0;
if (!variable_global_exists("ntl_console_autoscroll")) global.ntl_console_autoscroll = 1;
if (!variable_global_exists("ntl_console_history")) global.ntl_console_history = [];
if (!variable_global_exists("ntl_console_hist_idx")) global.ntl_console_hist_idx = 0;
try { ntl_console_history_load(); } catch (e) { ntl_log("console", "[ntl] events/Create_0.gml:20 command history restore failed: " + string(e)); }   // restore the command history from last time

// Config **must be loaded before** i18n: the console UI language comes from config.json's lang.
// With the order reversed, the log shows "[i18n] language: en (config en)" first and "[cfg] parsed field: ... lang=zh" after
// -> the zh in the config is ignored and the console stays English (the chapter selector shows Chinese only because it does not go through i18n).
try { if (!variable_global_exists("ntl_cfg")) ntl_config_load(); }
catch (e) { ntl_log("cfg", "[ntl] events/Create_0.gml config preload failed: " + string(e)); }

// Chinese/English i18n (only covers content added by Neutraled)
if (!variable_global_exists("ntl_i18n")) ntl_i18n_init();

// Built-in console commands (43 of them in 5 groups; mod commands carry a modid: prefix)
if (!variable_global_exists("ntl_console_cmds")) global.ntl_console_cmds = ds_map_create();
ntl_console_cmds_builtin();

// Startup script (Neutraled/autorun.console, one command per line) -- reproducible scenarios for players/developers
ntl_console_autorun("");

// Console startup messages (so it is not empty when the player opens it)
ntl_console_log("Neutraled API " + global.ntl_version + "  " + ntl_t("console.empty"));
ntl_console_log("");

ntl_log("core", "controller ready (room=" + string(room) + ")");
return 0;
