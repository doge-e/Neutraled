/// ntl_agent_kv(key, valueJson) -- produce `"key":value` (**no leading comma**; the caller decides the separator)
return ntl_agent_esc(argument[0]) + ":" + string(argument[1]);
