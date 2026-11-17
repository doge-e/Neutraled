/// ntl_agent_kv(key, valueJson) —— 生成 `"key":value`（**不带前导逗号**，由调用方决定分隔）
return ntl_agent_esc(argument[0]) + ":" + string(argument[1]);
