/// ntl_console_autorun(path) -- run the start-up script (one console command per line, lines starting with # are comments)
/// Default path: Neutraled/autorun.console (save area) -- for mod developers to build reproducible test scenarios
var _p = (argument_count > 0) ? string_trim(string(argument[0])) : "";
var _explicit = (_p != "");
if (_p == "") _p = "Neutraled/autorun.console";
if (!file_exists(_p))
{
    if (_explicit) ntl_console_log(ntl_ts("au.nofile", [_p]));
    else
    {
        // ★ anti-usability fix: when the default script was missing it used to print nothing, so users thought the command was broken or did nothing.
        //   now it says so clearly: there is no start-up script, here is the default path, here is how to use it.
        ntl_console_log(ntl_ts("au.none_default", [_p]));
        ntl_console_log(ntl_t("au.howto"));
    }
    return 0;
}
var _n = 0;
var _bad = 0;
var _delay = 0;
var _queued = 0;
if (!variable_global_exists("ntl_script_queue")) global.ntl_script_queue = [];
var _f = file_text_open_read(_p);
if (_f == -1) { ntl_console_log(ntl_t("out.fail") + ntl_ts("au.open_fail", [_p])); return 0; }
while (!file_text_eof(_f))
{
    var _ln = string_trim(file_text_read_string(_f));
    file_text_readln(_f);
    if (_ln == "") continue;
    if (string_copy(_ln, 1, 1) == "#") continue;
    // sleep <frames>: queue the **remaining lines** into the delay queue and advance them one per frame -- this lets a start-up script express things like "get into the game and then check"
    if (string_copy(_ln, 1, 6) == "sleep ")
    {
        var _wait = max(1, floor(real(string_trim(string_delete(_ln, 1, 6)))));
        _delay += _wait;
        while (!file_text_eof(_f))
        {
            var _rest = string_trim(file_text_read_string(_f));
            file_text_readln(_f);
            if (_rest == "" || string_copy(_rest, 1, 1) == "#") continue;
            var _sub = (string_copy(_rest, 1, 6) == "sleep ")
                ? max(1, floor(real(string_trim(string_delete(_rest, 1, 6)))))
                : 0;
            if (_sub > 0) { _delay += _sub; continue; }
            array_push(global.ntl_script_queue, [_delay, _rest]);
            _queued += 1;
        }
        break;
    }
    // Per-command fault tolerance: one bad command in the script must not crash the game at start-up
    try { ntl_console_exec(_ln); _n += 1; }
    catch (e)
    {
        ntl_console_log(ntl_t("au.fail_head") + _ln + " → " + string(e));
        ntl_log("autorun", "Command failed: " + _ln + " → " + string(e));
        _bad += 1;
    }
}
file_text_close(_f);
if (_queued > 0) ntl_console_log(ntl_ts("au.queued", [string(_queued), string(_delay)]));
ntl_console_log(ntl_ts("au.immediate", [string(_n), ((_bad > 0) ? ntl_ts("au.failed_part", [string(_bad)]) : ""), _p]));
return _n;
