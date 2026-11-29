/// ntl_kb_guard_string() -- returns an empty string while the console is open
if (variable_global_exists("ntl_console_open") && global.ntl_console_open) return "";
return keyboard_string;
