/// ntl_agent_vk_released(vk) -- was the virtual key released this frame
if (!variable_global_exists("ntl_vk_release")) return false;
if (!variable_global_exists("ntl_agent_frame")) return false;
var _k = string(argument[0]);
if (!ds_map_exists(global.ntl_vk_release, _k)) return false;
var _r = ds_map_find_value(global.ntl_vk_release, _k);
// same as pressed: allow the injection frame and the next one (Step execution order is not deterministic)
return (_r >= 0) && (global.ntl_agent_frame - _r <= 1);
