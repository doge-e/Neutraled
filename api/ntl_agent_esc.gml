/// ntl_agent_esc -- ASCII-safe JSON string (with quotes)
/// ★ ntl_json_esc is not used: it writes Chinese to disk verbatim, while file_text_write_string writes GBK (hard pitfall 17),
///   so the bytes the agent side reads are garbled. Here anything non-ASCII becomes \uXXXX => pure ASCII output, identical bytes under GBK/UTF-8.
/// ★ Everything is built with chr(34)/chr(92), with no backslash escapes in the source -- GML's \" escape is unreliable,
///   and the first implementation had its leading quote swallowed by it (state.json became {"boot":65539741"}).
var _s = string(argument[0]);
var _Q = chr(34);
var _B = chr(92);
var _hex = "0123456789abcdef";
var _n = string_length(_s);
var _out = _Q;
for (var _i = 1; _i <= _n; _i += 1)
{
    var _c = string_char_at(_s, _i);
    var _o = ord(_c);
    if (_o == 34) _out += _B + _Q;
    else if (_o == 92) _out += _B + _B;
    else if (_o == 10) _out += _B + "n";
    else if (_o == 13) _out += _B + "r";
    else if (_o == 9) _out += _B + "t";
    else if (_o >= 32 && _o <= 126) _out += _c;
    else if (_o >= 0 && _o <= 65535)
    {
        var _v = _o;
        var _e = "";
        for (var _k = 0; _k < 4; _k += 1)
        {
            _e = string_char_at(_hex, (_v mod 16) + 1) + _e;
            _v = floor(_v / 16);
        }
        _out += _B + "u" + _e;
    }
    else _out += _B + "uFFFD";
}
return _out + _Q;
