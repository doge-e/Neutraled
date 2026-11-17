/// ntl_agent_vk_released(vk) —— 虚拟键本帧是否刚松开
if (!variable_global_exists("ntl_vk_release")) return false;
if (!variable_global_exists("ntl_agent_frame")) return false;
var _k = string(argument[0]);
if (!ds_map_exists(global.ntl_vk_release, _k)) return false;
var _r = ds_map_find_value(global.ntl_vk_release, _k);
// 同 pressed：允许注入帧与下一帧（Step 执行顺序不确定）
return (_r >= 0) && (global.ntl_agent_frame - _r <= 1);
