/// ntl_is_ascii(s) -- 1 when everything is ASCII (decides whether to switch to the CJK font: pure ASCII should use the game's own font to blend in)
var _s = string(argument[0]);
var _n = string_length(_s);
for (var _i = 1; _i <= _n; _i += 1)
{
    if (string_ord_at(_s, _i) > 127) return 0;
}
return 1;