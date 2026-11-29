/// ntl_console_history_save() -- save the command history to a file (restorable on the next start)
/// ★ The return value is now the **full path written** (returns "" when there is no history).
///   The old version returned 0/1 and the caller hard-coded a relative-path hint, so the user had no idea where the file was.
if (!variable_global_exists("ntl_console_history")) return "";
var _path = program_directory + "Neutraled/console-history.txt";
var _h = global.ntl_console_history;
var _n = array_length(_h);
if (_n == 0) return "";
var _out = "";
var _start = max(0, _n - 100);
for (var _i = _start; _i < _n; _i += 1) _out += string(_h[_i]) + chr(10);
// Make sure the directory exists (GM does not create directories, and file_text_open_write fails silently)
ntl_ensure_dir(_path);
try { var _f = file_text_open_write(_path); file_text_write_string(_f, _out); file_text_close(_f); }
catch (e) { ntl_log("console", "[ntl] ntl_console_history_save.gml:13 failed to save command history: " + string(e)); }
return _path;
