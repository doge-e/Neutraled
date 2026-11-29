/// ntl_rt_parentdir(path) -- strip the last segment (take the parent directory); the return value ends with "/"
/// Example: "E:/game/chapter4_windows/" -> "E:/game/"
/// Purpose: the chapter process's program_directory is <game root>/chapterN_windows/, while the junction target is under the game root
var _p = string(argument[0]);
_p = string_replace_all(_p, chr(92), "/");
while (string_length(_p) > 1 && string_char_at(_p, string_length(_p)) == "/") { _p = string_delete(_p, string_length(_p), 1); }
var _pos = 0;
for (var _i = string_length(_p); _i >= 1; _i -= 1)
{
    if (string_char_at(_p, _i) == "/") { _pos = _i; break; }
}
if (_pos <= 0) return "";
return string_copy(_p, 1, _pos);