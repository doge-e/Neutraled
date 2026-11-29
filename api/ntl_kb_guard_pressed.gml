/// ntl_kb_guard_pressed(key) -- console / agent guard for keyboard_check_pressed
var _k = argument[0];
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return false;
// ★ Agent mode (P3): virtual keys take priority; in exclusive mode real keys are all swallowed (the player cannot operate the game)
if (variable_global_exists("ntl_agent_on") && global.ntl_agent_on == 1)
{
    // Diagnostic counters: verify "does the game actually go through the guard" -- the probe command shows these two numbers
    if (!variable_global_exists("ntl_guard_calls")) global.ntl_guard_calls = 0;
    global.ntl_guard_calls += 1;
    if (ntl_agent_vk_pressed(_k)) { global.ntl_guard_hits += 1; return true; }
    if (ntl_agent_gate() == 1) return false;
}
else if (variable_global_exists("ntl_skip_on") && global.ntl_skip_on == 1)
{
    // "skip story" (skipstory): when agent is not enabled (the player typing skipstory in the console)
    // virtual keys are allowed to work too, otherwise this feature would be completely unresponsive on the player side.
    if (ntl_agent_vk_pressed(_k)) return true;
}
return keyboard_check_pressed(_k);