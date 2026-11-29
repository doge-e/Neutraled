/// ntl_agent_gate() —— 1 = the agent holds exclusive control (real input must be swallowed)
if (!variable_global_exists("ntl_agent_on")) return 0;
if (global.ntl_agent_on != 1) return 0;
if (!variable_global_exists("ntl_agent_exclusive")) return 0;
return (global.ntl_agent_exclusive == 1) ? 1 : 0;
