/// ntl_kb_guard_pressed(key) —— keyboard_check_pressed 的控制台 / agent 守卫
var _k = argument[0];
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return false;
// ★ Agent 模式（P3）：虚拟键优先；独占时真实键一律吞掉（玩家无法操作游戏）
if (variable_global_exists("ntl_agent_on") && global.ntl_agent_on == 1)
{
    // 诊断计数：验证「游戏到底有没有走 guard」——probe 命令会显示这两个数
    if (!variable_global_exists("ntl_guard_calls")) global.ntl_guard_calls = 0;
    global.ntl_guard_calls += 1;
    if (ntl_agent_vk_pressed(_k)) { global.ntl_guard_hits += 1; return true; }
    if (ntl_agent_gate() == 1) return false;
}
else if (variable_global_exists("ntl_skip_on") && global.ntl_skip_on == 1)
{
    // 「跳过剧情」（skipstory）：agent 未开启时（玩家自己在控制台敲 skipstory）
    // 也允许虚拟键生效，否则玩家侧这个功能就完全没反应。
    if (ntl_agent_vk_pressed(_k)) return true;
}
return keyboard_check_pressed(_k);