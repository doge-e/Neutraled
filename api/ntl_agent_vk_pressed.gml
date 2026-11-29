/// ntl_agent_vk_pressed(vk) -- whether the virtual key was just pressed this frame (true only on the injected frame)
if (!variable_global_exists("ntl_vk_press")) return false;
if (!variable_global_exists("ntl_agent_frame")) return false;
var _k = string(argument[0]);
if (!ds_map_exists(global.ntl_vk_press, _k)) return false;
var _p = ds_map_find_value(global.ntl_vk_press, _k);
// Window = injection frame + the next frame: which runs first, the Step of game objects or the Step of obj_ntl_core, is decided by depth,
// and menu/dialogue objects are often earlier -> they have already read the keys on the injection frame, so it can only be added on the next frame.
// (keyboard_check_pressed for a real keyboard is also "true for all callers in the same frame", so a 1-frame window does not change the semantics.)
return (_p >= 0) && (global.ntl_agent_frame - _p <= 1);
