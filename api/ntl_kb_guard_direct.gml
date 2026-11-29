/// ntl_kb_guard_direct(key) —— console / agent guard for keyboard_check_direct
var _k = argument[0];
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return false;
if (variable_global_exists("ntl_agent_on") && global.ntl_agent_on == 1)
{
    // Diagnostic counters: verify whether the game really goes through the guard —— the probe command shows these two numbers
    if (!variable_global_exists("ntl_guard_calls")) global.ntl_guard_calls = 0;
    global.ntl_guard_calls += 1;
    if (ntl_agent_vk_down(_k)) { global.ntl_guard_hits += 1; return true; }
    if (ntl_agent_gate() == 1) return false;
}
else if (variable_global_exists("ntl_skip_on") && global.ntl_skip_on == 1)
{
    // "Skip story" (skipstory): when the agent is off (the player types skipstory in the console themselves)
    // let virtual keys take effect too, otherwise this feature does nothing at all on the player side.
    if (ntl_agent_vk_down(_k)) return true;
}
return keyboard_check_direct(_k);