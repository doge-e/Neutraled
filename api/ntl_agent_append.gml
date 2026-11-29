/// ntl_agent_append(path, text) - append one line (pure ASCII content)
var _p = string(argument[0]);
var _t = string(argument[1]);
ntl_ensure_dir(_p);
// ★ Create an empty file first when it does not exist: file_text_open_append returns -1 for nonexistent paths on some GM run times
if (!file_exists(_p)) { var _fw = file_text_open_write(_p); if (_fw != -1) file_text_close(_fw); }
var _f = -1;
try { _f = file_text_open_append(_p); } catch (e_a) { _f = -1; }
if (_f == -1) return 0;
try { file_text_write_string(_f, _t); file_text_writeln(_f); } catch (e_a2) { }
try { file_text_close(_f); } catch (e_a3) { }
return 1;
