/// ntl_kb_guard_released(key) -- console / agent guard for keyboard_check_released
var _k = argument[0];
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return false;
if (variable_global_exists("ntl_agent_on") && global.ntl_agent_on == 1)
{
    // diagnostic counters: to verify whether the game actually goes through the guard -- the probe command shows both numbers
    if (!variable_global_exists("ntl_guard_calls")) global.ntl_guard_calls = 0;
    global.ntl_guard_calls += 1;
    if (ntl_agent_vk_released(_k)) { global.ntl_guard_hits += 1; return true; }
    if (ntl_agent_gate() == 1) return false;
}
else if (variable_global_exists("ntl_skip_on") && global.ntl_skip_on == 1)
{
    // "skip story" (skipstory): when the agent is not enabled (the player typing skipstory in the console themselves),
    // virtual keys must still work, otherwise this feature does nothing at all on the player side.
    if (ntl_agent_vk_released(_k)) return true;
}
return keyboard_check_released(_k);