/// ntl_agent_esc —— ASCII-safe JSON 字符串（带引号）
/// ★ 不用 ntl_json_esc：它把中文原样写盘，而 file_text_write_string 按 GBK 落盘（硬坑 17），
///   agent 侧读到的字节会乱。这里非 ASCII 一律 \uXXXX ⇒ 输出纯 ASCII，GBK/UTF-8 字节一致。
/// ★ 全部用 chr(34)/chr(92) 构造，源码里不出现反斜杠转义 —— GML 的 \" 转义不可靠，
///   第一次实现就是被它吞掉了开头的引号（state.json 变成 {"boot":65539741"}）。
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
