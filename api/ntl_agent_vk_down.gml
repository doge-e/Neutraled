/// ntl_agent_vk_down(vk) —— 虚拟键当前是否处于按下状态（agent 注入用）
if (!variable_global_exists("ntl_vk_down")) return false;
var _k = string(argument[0]);
if (!ds_map_exists(global.ntl_vk_down, _k)) return false;
return (ds_map_find_value(global.ntl_vk_down, _k) == 1);
