/// ntl_modmenu_step() -- the panel's timers and state sync (called every frame by api/events/Step_1.gml)
/// ★ The panel's own key handling is **not here**: the panel is already a page in the game's submenu system (id 51),
///   input is handled by ntl_modmenu_page_step() injected into obj_darkcontroller (same frame as the game, same key buffer).
/// This does only three things: message countdown, deploy-exit countdown, and aligning global.ntl_modmenu_open with the real submenu.
if (!variable_global_exists("ntl_modmenu_open")) global.ntl_modmenu_open = 0;
if (!variable_global_exists("ntl_modmenu_msg")) global.ntl_modmenu_msg = "";
if (!variable_global_exists("ntl_modmenu_msg_frames")) global.ntl_modmenu_msg_frames = 0;
if (!variable_global_exists("ntl_modmenu_exit")) global.ntl_modmenu_exit = 0;
if (!variable_global_exists("ntl_modmenu_view")) global.ntl_modmenu_view = "main";

if (global.ntl_modmenu_msg_frames > 0)
{
    global.ntl_modmenu_msg_frames -= 1;
    if (global.ntl_modmenu_msg_frames <= 0) global.ntl_modmenu_msg = "";
}

if (global.ntl_modmenu_exit > 0)
{
    global.ntl_modmenu_exit -= 1;
    if (global.ntl_modmenu_exit <= 0)
    {
        ntl_log("modmenu", "[Panel] exiting the game, handing off to the watcher process to redeploy");
        game_end();
    }
}

// Align with game state: panel = submenu 51. When the player presses X back to the menu, or the menu is closed wholesale,
// the flag must fall back to 0, otherwise the next frame thinks the panel is still open.
var _in = (variable_global_exists("submenu") && global.submenu == 51);
if (_in)
{
    global.ntl_modmenu_open = 1;
}
else if (global.ntl_modmenu_open == 1)
{
    global.ntl_modmenu_open = 0;
    global.ntl_modmenu_view = "main";
}
return 0;
