/// ntl_console_run(path) -- execute a command script file
///
/// ★ Automation (user request): write common operations as scripts and run them in batch with one command.
///
/// Script format (.ntlcmd / .txt):
///   # lines starting with # or // are comments
///   log begin automation
///   goto 4
///   sleep 60
///   screenshot after_load
///   eval Kristal.getFlag("wr_set")
///
/// Path resolution order:
///   1) absolute path / relative to the game directory
///   2) Neutraled/scripts/<name>
///   3) scripts/<name> under the current mod directory
var _p = string(argument[0]);
if (_p == "") { ntl_console_log(ntl_t("run.u")); return 0; }

var _cands = [];
array_push(_cands, _p);
array_push(_cands, program_directory + "Neutraled/scripts/" + _p);
if (variable_global_exists("ntl_lua_mod_dir"))
    array_push(_cands, string(global.ntl_lua_mod_dir) + "scripts/" + _p);
if (string_pos(".", _p) <= 0)
{
    var _n2 = array_length(_cands);
    for (var _i = 0; _i < _n2; _i += 1) array_push(_cands, _cands[_i] + ".ntlcmd");
}

var _found = "";
for (var _i = 0; _i < array_length(_cands); _i += 1)
{
    if (file_exists(_cands[_i])) { _found = _cands[_i]; break; }
}
if (_found == "")
{
    ntl_console_log(ntl_ts("run.nofile", [_p]));
    return 0;
}

var _txt = ntl_live_file_read(_found);
if (_txt == undefined) { ntl_console_log(ntl_t("run.readfail")); return 0; }

// Execute line by line
var _lines = string_split(_txt, chr(10));
var _ran = 0;
ntl_console_log(ntl_ts("run.head", [_found, array_length(_lines)]));
for (var _i = 0; _i < array_length(_lines); _i += 1)
{
    var _line = string_trim(_lines[_i]);
    if (string_length(_line) == 0) continue;
    if (string_copy(_line, 1, 1) == "#") continue;
    if (string_copy(_line, 1, 2) == "//") continue;
    ntl_console_exec(_line);
    _ran += 1;
    if (_ran > 500) { ntl_console_log(ntl_t("run.toolong")); break; }
}
ntl_console_log(ntl_ts("run.done", [_ran]));
return _ran;
