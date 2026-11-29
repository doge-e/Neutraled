// obj_ntl_core :: Draw GUI -- topmost drawing
// Order: game UI first, then the Neutraled map/player, then the console (always on top)
ntl_root_draw();                                    // Chapter selector UI

// Neutraled map navigation demo (takes over the screen when a player exists)
if (variable_global_exists("ntl_player") && variable_global_exists("ntl_test_map"))
{
    var _mp = global.ntl_test_map;
    var _cx = variable_global_exists("ntl_cam_x") ? global.ntl_cam_x : 0;
    var _cy = variable_global_exists("ntl_cam_y") ? global.ntl_cam_y : 0;
    if (ds_map_find_value(_mp, "ok") == 1)
    {
        // Full-screen backdrop (so nothing below shows through)
        draw_set_alpha(1);
        draw_set_color(c_black);
        draw_rectangle(0, 0, room_width, room_height, false);
        // Map
        ntl_map_draw(_mp, _cx, _cy);
        // Kristal object instances
        ntl_obj_draw(_cx, _cy);
        // Player
        ntl_player_draw();
        // Nearby interactable objects: draw a highlight box + hint
        if (variable_global_exists("ntl_near_obj") && global.ntl_near_obj != undefined)
        {
            var _no = global.ntl_near_obj;
            var _ox = ds_map_find_value(_no, "x") - _cx;
            var _oy = ds_map_find_value(_no, "y") - _cy;
            var _ow = ds_map_find_value(_no, "w");
            var _oh = ds_map_find_value(_no, "h");
            draw_set_alpha(0.6);
            draw_set_color(c_yellow);
            if (_ow > 0 && _oh > 0) draw_rectangle(_ox, _oy, _ox + _ow, _oy + _oh, true);
            else draw_circle(_ox, _oy, 10, true);
            draw_set_alpha(1);
            draw_set_color(c_yellow);
            draw_text(_ox, _oy - 18, "[E] " + string(global.ntl_near_name));
        }
        else
        {
            // Nearby interactable objects: draw a highlight box + hint
        }

        // Hint bar
        draw_set_color(c_white);
        draw_text(12, 8, "Neutraled  |  " + ntl_t("hud.move") + "  |  " + ntl_t("hud.interact") + "  |  " + ntl_t("hud.console"));
        var _ic = variable_global_exists("ntl_interact_count") ? global.ntl_interact_count : 0;
        var _nc = variable_global_exists("ntl_near_count") ? global.ntl_near_count : 0;
        draw_text(12, 26, ntl_t("hud.near") + ": " + string(_nc) + "   " + ntl_t("hud.interacted") + ": " + string(_ic));
        if (variable_global_exists("ntl_interact_name") && string_length(string(global.ntl_interact_name)) > 0)
            draw_text(12, 44, ntl_t("hud.last_interact") + ": " + string(global.ntl_interact_name));
    }
}

ntl_draw_mods();
try { ntl_loop_emit("draw"); } catch (e) { ntl_log("loop", "[ntl] events/Draw_64.gml:56 ntl_loop_emit(draw) caught: " + string(e)); }
ntl_live_emit("on_draw", 0);
// The mod settings panel is not drawn on the GUI layer: it is a page of the game's submenu 51, drawn by the injected code in obj_darkcontroller
if (global.ntl_console_open) ntl_console_draw();   // the console is always on top
return 0;