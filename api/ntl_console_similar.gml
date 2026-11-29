/// ntl_console_similar(a, b) -- command name similarity score (used for "did you mean xxx"; the higher the closer, 0 = unrelated)
var _a = string_lower(string(argument[0]));
var _b = string_lower(string(argument[1]));
var _la = string_length(_a);
var _lb = string_length(_b);
if (_la <= 0 || _lb <= 0) return 0;
if (_a == _b) return 100;

var _min = min(_la, _lb);
var _pre = 0;
while (_pre < _min)
{
    if (string_char_at(_a, _pre + 1) != string_char_at(_b, _pre + 1)) break;
    _pre += 1;
}
if (_pre == _min) return 50 + _min;                                        // one is a prefix of the other
if (string_pos(_a, _b) > 0 || string_pos(_b, _a) > 0) return 20 + _pre;    // containment
if (_pre >= 2) return _pre;                                                // common prefix (the tail is mistyped)
if (string_char_at(_a, 1) == string_char_at(_b, 1)) return 2;              // same first letter, weak hint
return 0;
