// ntl_log(tag, msg) -- write the run log (relative path, redirected by the sandbox to %LOCALAPPDATA%\DELTARUNE\)
var _tag = string(argument[0]);
var _msg = string(argument[1]);

if (!variable_global_exists("ntl_log_path")) return 0;
if (!variable_global_exists("ntl_log_ok")) global.ntl_log_ok = true;
if (!variable_global_exists("ntl_log_lines")) global.ntl_log_lines = 0;
// ★ Defect 2 fix: a failed write no longer means "one failure, this process stays mute forever".
//   global.ntl_log_fail_n = calls accumulated since the failure; open is retried once every 60 calls (~1 second @60fps).
//   On the happy path the hot path adds only one integer comparison, with no file system probing at all (no disk probe every frame).
if (!variable_global_exists("ntl_log_fail_n")) global.ntl_log_fail_n = 0;

var _retry = 0;
if (global.ntl_log_ok) _retry = 1;
else
{
    global.ntl_log_fail_n += 1;
    if (global.ntl_log_fail_n >= 60) _retry = 1;
}

var _wrote = 0;
if (_retry == 1)
{
    // A deleted directory / a temporarily busy disk can both heal by themselves: directory probing happens only on the two rare paths, "first call in this process" and "retry"
    if (!variable_global_exists("ntl_log_dir_ready") || global.ntl_log_fail_n > 0)
    {
        global.ntl_log_dir_ready = 1;
        ntl_ensure_dir(global.ntl_log_path);
    }

    var _f = -1;
    try { _f = file_text_open_append(global.ntl_log_path); } catch (e) { _f = -1; }
    if (_f != -1)
    {
        var _wasDown = (global.ntl_log_ok) ? 0 : 1;
        file_text_write_string(_f, "[" + _tag + "] " + _msg);
        file_text_writeln(_f);
        if (_wasDown == 1)
        {
            // Recovery itself must leave a trace: otherwise the log between failure and recovery is silently lost and the reader cannot see where the gap is
            file_text_write_string(_f, "[log] log writing recovered (about " + string(global.ntl_log_fail_n) + " calls previously failed to write)");
            file_text_writeln(_f);
        }
        file_text_close(_f);
        global.ntl_log_ok = true;
        global.ntl_log_fail_n = 0;
        _wrote = 1;
    }
    else
    {
        global.ntl_log_ok = false;
        global.ntl_log_fail_n = 0;
    }
}
if (_wrote == 0) show_debug_message("[Neutraled/" + _tag + "] " + _msg);

global.ntl_log_lines += 1;
return 0;
