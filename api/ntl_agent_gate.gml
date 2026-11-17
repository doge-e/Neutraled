/// ntl_agent_gate() —— 1 = agent 正在独占（真实输入必须被吞掉）
if (!variable_global_exists("ntl_agent_on")) return 0;
if (global.ntl_agent_on != 1) return 0;
if (!variable_global_exists("ntl_agent_exclusive")) return 0;
return (global.ntl_agent_exclusive == 1) ? 1 : 0;
