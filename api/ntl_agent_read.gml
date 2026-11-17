/// ntl_agent_read(path) —— 整文件读（剥 BOM）。不存在返回空串。
/// 复用 ntl_live_file_read：它已经处理了 BOM（74 个 mod 里 23 个 mod.json 带 BOM 的坑）。
return ntl_live_file_read(argument[0]);
