/// ntl_agent_append(path, text) —— 追加写一行（纯 ASCII 内容）
var _p = string(argument[0]);
var _t = string(argument[1]);
ntl_ensure_dir(_p);
// ★ 文件不存在时先建一个空文件：file_text_open_append 在某些 GM 运行时上对不存在路径返回 -1
if (!file_exists(_p)) { var _fw = file_text_open_write(_p); if (_fw != -1) file_text_close(_fw); }
var _f = -1;
try { _f = file_text_open_append(_p); } catch (e_a) { _f = -1; }
if (_f == -1) return 0;
try { file_text_write_string(_f, _t); file_text_writeln(_f); } catch (e_a2) { }
try { file_text_close(_f); } catch (e_a3) { }
return 1;
