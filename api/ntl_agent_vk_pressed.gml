/// ntl_agent_vk_pressed(vk) —— 虚拟键本帧是否刚按下（只在注入的那一帧为真）
if (!variable_global_exists("ntl_vk_press")) return false;
if (!variable_global_exists("ntl_agent_frame")) return false;
var _k = string(argument[0]);
if (!ds_map_exists(global.ntl_vk_press, _k)) return false;
var _p = ds_map_find_value(global.ntl_vk_press, _k);
// 窗口 = 注入帧 + 下一帧：游戏对象的 Step 与 obj_ntl_core 的 Step 谁先执行由 depth 决定，
// 菜单/对话这类对象往往更早 ⇒ 注入那一帧它们已经读过按键了，只能在下一帧补上。
// （真实键盘的 keyboard_check_pressed 也是「同一帧所有调用者都为真」，所以窗口 1 帧不改变语义。）
return (_p >= 0) && (global.ntl_agent_frame - _p <= 1);
