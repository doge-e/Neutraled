/// ntl_agent_vk(name) -- key name -> virtual key code (-1 = not recognised)
/// Supported: arrow keys / enter / esc / space / tab / shift / ctrl / alt / backspace / delete
///       f1..f12 / a single letter a-z (case-insensitive) / a single digit 0-9 / a decimal vk number (e.g. "90")
var _n = string_lower(string_trim(string(argument[0])));
if (_n == "up") return vk_up;
if (_n == "down") return vk_down;
if (_n == "left") return vk_left;
if (_n == "right") return vk_right;
if (_n == "enter" || _n == "return") return vk_enter;
if (_n == "esc" || _n == "escape") return vk_escape;
if (_n == "space") return vk_space;
if (_n == "tab") return vk_tab;
if (_n == "shift") return vk_shift;
if (_n == "ctrl" || _n == "control") return vk_control;
if (_n == "alt") return vk_alt;
if (_n == "backspace" || _n == "bs") return vk_backspace;
if (_n == "delete" || _n == "del") return vk_delete;
if (_n == "home") return vk_home;
if (_n == "end") return vk_end;
if (_n == "pageup" || _n == "pgup") return vk_pageup;
if (_n == "pagedown" || _n == "pgdn") return vk_pagedown;
if (_n == "f1") return vk_f1;
if (_n == "f2") return vk_f2;
if (_n == "f3") return vk_f3;
if (_n == "f4") return vk_f4;
if (_n == "f5") return vk_f5;
if (_n == "f6") return vk_f6;
if (_n == "f7") return vk_f7;
if (_n == "f8") return vk_f8;
if (_n == "f9") return vk_f9;
if (_n == "f10") return vk_f10;
if (_n == "f11") return vk_f11;
if (_n == "f12") return vk_f12;
if (string_length(_n) == 1)
{
    var _o = ord(_n);
    if (_o >= 97 && _o <= 122) return _o - 32;   // the vk of a-z -> A-Z (GML vk codes use the uppercase letter)
    if (_o >= 48 && _o <= 57) return _o;
}
if (_n != "" && string_digits(_n) == _n) return real(_n);
return -1;
