/// ntl_modmenu_close() -- close the panel: go back to the game's settings menu page (submenu 30)
if (variable_global_exists("submenu") && global.submenu == 51) global.submenu = 30;
global.ntl_modmenu_open = 0;
global.ntl_modmenu_view = "main";
global.ntl_modmenu_msg = "";
global.ntl_modmenu_msg_frames = 0;
global.ntl_modmenu_exit = 0;
ntl_log("modmenu", "[Panel] closed");
return 0;
