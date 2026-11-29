/// ntl_console_save(name) —— save the entire console output to a file
// handy for sending the log to someone for troubleshooting
var _nm = string_trim(string(argument[0]));
if (_nm == "") _nm = "console-" + string(current_time);
var _path = program_directory + "Neutraled/logs/" + _nm + ".txt";

// Make sure the directory exists (GM does not create directories automatically and file_text_open_write fails silently)
ntl_ensure_dir(_path);
// Make sure the directory exists (GM's file_text_open_write does not create directories)
try { if (!directory_exists(program_directory + "Neutraled/logs/")) { } } catch (e) { ntl_log("console", "[ntl] ntl_console_save.gml:10 Failed to check log directory: " + string(e)); }

var _n = ds_list_size(global.ntl_console_lines);
var _out = "";
// header info
_out += ntl_t("save.head") + chr(10);
// ★ current_datetime_string does **not exist** in this GameMaker runtime (measured: executing it throws
//   "Variable <unknown_object>.current_datetime_string not set before reading it" → the whole Create event aborts and
//   the game shows a Code Error). Use the standard date_current_datetime() + date_datetime_string() instead.
var _now = "?";
try { _now = date_datetime_string(date_current_datetime()); }
catch (e) { _now = string(current_time); }
_out += ntl_ts("save.time", [_now]) + chr(10);
_out += "Neutraled: " + global.ntl_version + "  live " + global.ntl_live_api + chr(10);
_out += ntl_ts("save.lang", [global.ntl_lang]) + chr(10);
_out += ntl_ts("save.lines", [string(_n)]) + chr(10);
if (variable_global_exists("ntl_console_dropped") && global.ntl_console_dropped > 0) _out += ntl_ts("save.dropped", [string(global.ntl_console_dropped)]) + chr(10);
_out += "================================" + chr(10) + chr(10);
for (var _i = 0; _i < _n; _i += 1) _out += string(ds_list_find_value(global.ntl_console_lines, _i)) + chr(10);

try
{
    var _f = file_text_open_write(_path);
    file_text_write_string(_f, _out);
    file_text_close(_f);
    ntl_console_log(ntl_ts("save.ok", [_path]));
}
catch (e) { ntl_console_log(ntl_ts("save.fail", [e])); }
return _path;
