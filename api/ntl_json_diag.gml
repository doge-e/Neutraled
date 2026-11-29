/// ntl_json_diag() -- one-shot diagnostic: the read/parse path of Neutraled/mods.json in this build (to rule out "0 loaded").
/// real root cause (settled 2026-10-02, see the comment at builder/Program.cs:2432): the C# default encoder writes Chinese mod names as \uXXXX,
///   and GameMaker's json_parse cannot swallow \uXXXX ⇒ the whole manifest fails to parse ⇒ the panel always says "0 loaded".
/// this log line is kept for **one-key diagnosis on the next device run**: it prints the escape count / parse count / raw head plus a synthetic control set
///   (the control set contains one \uXXXX escaped sample, so it is directly visible whether json_parse swallows it). Can be removed before the 1.0.1 release.
if (variable_global_exists("ntl_json_diag_done")) return 0;
global.ntl_json_diag_done = 1;

var _p = string(working_directory) + "Neutraled/mods.json";
var _txt = file_exists(_p) ? ntl_live_file_read(_p) : "";
var _hd = string_copy(_txt, 1, 90);
_hd = string_replace_all(_hd, chr(13), "");
_hd = string_replace_all(_hd, chr(10), "<NL>");

// synthetic control set: each case has its own try, an exception does not stop the rest (a json_parse failure throws in GM)
var _syn = "";
var _cases = ["[]", "[1,2,3]", "[{\"Id\":\"a\"},{\"Id\":\"b\"}]", "{\"mods\":[{\"Id\":\"a\"}]}",
    "{\"version\":1,\"mods\":[]}", "{\"n\":\"\\u51B0\"}", "{\"n\":\"冰\"}"];
for (var _i = 0; _i < array_length(_cases); _i += 1)
{
    var _s = _cases[_i];
    var _r = undefined;
    var _bad = 0;
    try { _r = json_parse(_s); } catch (e) { _bad = 1; }
    var _k = "undefined";
    if (_bad == 1) _k = "exception";
    else if (is_array(_r)) _k = "array[" + string(array_length(_r)) + "]";
    else if (is_struct(_r)) _k = "struct";
    else if (is_string(_r)) _k = "string";
    else if (is_real(_r)) _k = "real";
    _syn += " | " + _s + " => " + _k;
}

// ★ order bug fix (2026-10-02): global.ntl_modmenu_loaded_diag used to be evaluated **before** ntl_modmenu_loaded()
//   ⇒ that global was not set yet ⇒ unset variable exception, and the whole log became "diagnostic script failed (ignored)".
//   now the counts are computed first, then the string is built, guarded by variable_global_exists.
var _ldc = -1;
try { _ldc = ntl_modmenu_loaded_count(); } catch (e) { _ldc = -2; }
var _ldn = -1;
try { var _a = ntl_modmenu_loaded(); _ldn = is_array(_a) ? array_length(_a) : -3; } catch (e) { _ldn = -4; }
var _esc = string_count("\\u", _txt);
var _dg = variable_global_exists("ntl_modmenu_loaded_diag") ? string(global.ntl_modmenu_loaded_diag) : "<unset>";

ntl_log("jdiag", "[jdiag] wd=" + string(working_directory) + " exists=" + string(file_exists(_p)) +
    " chars=" + string(string_length(_txt)) + " escapes=" + string(_esc) +
    " count=" + string(_ldc) + " list=" + string(_ldn) + " head=" + _hd);
ntl_log("jdiag", "[jdiag] raw=" + _dg);
ntl_log("jdiag", "[jdiag] control set:" + _syn);
return 1;