/// ntl_rt_savename(path?) —— take the last segment of a path (directory name / file name)
/// with no argument it uses game_save_id, i.e. the **save-area directory name** (the name of that junction under %LOCALAPPDATA%)
/// example: game_save_id = "C:\Users\x\AppData\Local\DELTARUNE\" -> returns "DELTARUNE"
/// use: the target directory convention for a dangling junction is <game root>\Neutraled\saves\<this name>
var _p = "";
if (argument_count >= 1) _p = string(argument[0]); else _p = string(game_save_id);
_p = string_replace_all(_p, chr(92), "/");
while (string_length(_p) > 1 && string_char_at(_p, string_length(_p)) == "/") { _p = string_delete(_p, string_length(_p), 1); }
var _pos = 0;
for (var _i = string_length(_p); _i >= 1; _i -= 1)
{
    if (string_char_at(_p, _i) == "/") { _pos = _i; break; }
}
var _nm = (_pos > 0) ? string_delete(_p, 1, _pos) : _p;
if (string_pos(":", _nm) > 0) return "";
return _nm;