/// ntl_err_friendly(err, ctxFile, ctxLine) - translate Lua's English error into Chinese + suggest a fix
/// Returns something like:
///   [file:line] called a function that does not exist
///     Lua:  attempt to call a nil value (global 'foo')
///     suggestion: check the spelling of the function name; or wrap the call in pcall
var _err = string(argument[0]);
var _file = (argument_count > 1) ? string(argument[1]) : "";
var _line = (argument_count > 2) ? argument[2] : -1;

if (_err == "") return "";

// ---- ★ Idempotency guard: the input is already friendly text rendered by this function (ntl_lua_rt_err renders once and stores it in
//      global.ntl_lua_err), so only prepend the location prefix and do not map it again - otherwise the caller (e.g. eval) rendering it once more
//      would print the "Lua: ..." original and the "suggestion: ..." line twice.
var _already = (string_pos(chr(10) + "        Lua:  ", _err) > 0) || (string_pos("        建议: ", _err) > 0 || string_pos("        advice: ", _err) > 0);
if (_already)
{
    var _loc0 = "";
    if (_file != "")
    {
        _loc0 = _file;
        if (_line >= 0) _loc0 += ":" + string(_line);
        _loc0 = "[" + _loc0 + "] ";
    }
    return _loc0 + _err;
}

var _zh = "";
var _advice = "";

// ---- Chinese mapping of common Lua errors ----
if (string_pos("attempt to call", _err) > 0)
{
    _zh = ntl_t("err.call");
    _advice = ntl_t("adv.call");
}
else if (string_pos("attempt to index", _err) > 0)
{
    _zh = ntl_t("err.index");
    _advice = ntl_t("adv.index");
}
else if (string_pos("attempt to perform arithmetic", _err) > 0)
{
    _zh = ntl_t("err.arith");
    _advice = ntl_t("adv.arith");
}
else if (string_pos("attempt to compare", _err) > 0)
{
    _zh = ntl_t("err.compare");
    _advice = ntl_t("adv.compare");
}
else if (string_pos("attempt to concatenate", _err) > 0)
{
    _zh = ntl_t("err.concat");
    _advice = ntl_t("adv.concat");
}
else if (string_pos("'end' expected", _err) > 0 || string_pos("'end'", _err) > 0)
{
    _zh = ntl_t("err.end");
    _advice = ntl_t("adv.end");
}
else if (string_pos("unexpected symbol", _err) > 0 || string_pos("unexpected token", _err) > 0)
{
    _zh = ntl_t("err.syntax");
    _advice = ntl_t("adv.syntax");
}
else if (string_pos("is not a function", _err) > 0)
{
    _zh = ntl_t("err.notfunc");
    _advice = ntl_t("adv.notfunc");
}
else if (string_pos("stack overflow", _err) > 0)
{
    _zh = ntl_t("err.stack");
    _advice = ntl_t("adv.stack");
}
else if (string_pos("execution budget", _err) > 0 || string_pos("while 次数", _err) > 0)
{
    _zh = ntl_t("err.budget");
    _advice = ntl_t("adv.budget");
}
else if (string_pos("module not found", _err) > 0 || string_pos("找不到模块", _err) > 0)
{
    _zh = ntl_t("err.module");
    _advice = ntl_t("adv.module");
}
else
{
    _zh = _err;   // Unrecognized: return as-is
    _advice = "";
}

// ---- Assemble ----
var _loc = "";
if (_file != "")
{
    _loc = _file;
    if (_line >= 0) _loc += ":" + string(_line);
    _loc = "[" + _loc + "] ";
}

var _out = _loc + _zh;
_out += chr(10) + "        Lua:  " + _err;
if (_advice != "") _out += chr(10) + ntl_ts("err.advice", [_advice]);
return _out;
