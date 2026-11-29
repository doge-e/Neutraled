/// ntl_console_style(key, value) -- console appearance settings
/// key: lines (displayed rows 5-30) / alpha (opacity 0.3-1.0) / font (font scale, not supported yet)
if (!variable_global_exists("ntl_console_lines_shown")) global.ntl_console_lines_shown = 14;
if (!variable_global_exists("ntl_console_alpha")) global.ntl_console_alpha = 0.88;

// ★ Usability-defect fix (measured 2026-09-28): the dispatcher ntl_console_exec passes in one whole argument string
//   (style lines 10 -> argument[0] = "lines 10"), while this used to read only argument[0] and
//   treat argument[1] as the value => "style lines 10" / "style alpha 0.7" always took the "no arguments" branch and the value never changed.
var _k = "";
var _v = "";
if (argument_count > 1)
{
    _k = string_lower(string_trim(string(argument[0])));
    _v = string_trim(string(argument[1]));
}
else
{
    var _raw = string_trim(string(argument[0]));
    var _sp = string_pos(" ", _raw);
    if (_sp > 0)
    {
        _k = string_lower(string_trim(string_copy(_raw, 1, _sp - 1)));
        _v = string_trim(string_delete(_raw, 1, _sp));
    }
    else _k = string_lower(_raw);
}

if (_k == "" || _v == "")
{
    ntl_console_log(ntl_t("style.head"));
    ntl_console_log(ntl_ts("style.lines", [global.ntl_console_lines_shown]));
    ntl_console_log(ntl_ts("style.alpha", [round(global.ntl_console_alpha * 100)]));
    ntl_console_log(ntl_t("style.usage"));
    return 0;
}

if (_k == "lines")
{
    var _n = real(_v);
    if (_n < 5) _n = 5;
    if (_n > 30) _n = 30;
    global.ntl_console_lines_shown = _n;
    ntl_console_log(ntl_ts("style.set_lines", [_n]));
    return 1;
}
if (_k == "alpha")
{
    var _a = real(_v);
    if (_a < 0.3) _a = 0.3;
    if (_a > 1.0) _a = 1.0;
    global.ntl_console_alpha = _a;
    ntl_console_log(ntl_ts("style.set_alpha", [round(_a * 100)]));
    return 1;
}
ntl_console_log(ntl_ts("style.unknown", [_k]));
return 0;
