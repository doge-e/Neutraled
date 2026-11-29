/// ntl_config_set_lang(code) -- write the language code back to Neutraled/config.json (other fields preserved)
/// Plain text-level replacement: there is no JSON serialization in the game, so hand-writing is the most reliable. Returns 1 on success / 0 on failure.
/// ★ 2026-09-27: write both copies (save area + game root; see the sandbox notes in ntl_config_paths.gml).
///   Read the text from "the last candidate that exists" (= game root takes priority), and after writing, write the same text back to all candidates so the two copies converge.
/// ★ 2026-09-29 fix for "duplicate lang keys": the criterion changed from "text unchanged after replacement" to an explicit _found -- when the language code to write
///   equals the current value in the file, the old criterion wrongly concluded "no lang field" and took the append branch, writing a second lang key;
///   reading duplicate keys in the builder with System.Text.Json throws "An item with the same key has already been added.
///   Key: lang", so --plugin-hooks / --lang-coverage / --plugin-list etc. all crash.
///   The same place also heals any legacy second lang key (deletes the whole pair including its separating comma), so the written file always has exactly one.
var _code = string_lower(string_trim(string(argument[0])));
if (_code == "") return 0;
var _paths = ntl_config_paths();
var _src = _paths[0];
for (var _pi = 0; _pi < array_length(_paths); _pi += 1)
{
    if (file_exists(_paths[_pi])) _src = _paths[_pi];
}
var _txt = ntl_config_read_text(_src);
var _out = _txt;
var _found = false;                                          // ★ The lang value was really found and replaced
var _p = string_pos("\"lang\"", _txt);
if (_p > 0)
{
    var _after = string_delete(_txt, 1, _p + 5);            // After "lang"
    var _ci = string_pos(":", _after);
    if (_ci > 0)
    {
        var _after2 = string_delete(_after, 1, _ci);        // After the colon
        var _q1 = string_pos("\"", _after2);
        if (_q1 > 0)
        {
            var _after3 = string_delete(_after2, 1, _q1);   // After the opening quote
            var _q2 = string_pos("\"", _after3);
            if (_q2 > 0)
            {
                var _absStart = _p + _ci + _q1 + 5;         // Index of the opening quote in _txt
                _out = string_delete(_txt, _absStart, _q2 + 1);
                _out = string_insert("\"" + _code + "\"", _out, _absStart);
                _found = true;
            }
        }
    }
}
if (!_found && _p <= 0)
{
    // No lang field at all: insert before the last }
    //   (if the lang key exists but its value is not a quoted string, leave the text untouched -- better not to write than to write a second copy)
    var _rb = 0;
    for (var _i = string_length(_txt); _i >= 1; _i -= 1)
    {
        if (string_char_at(_txt, _i) == "}") { _rb = _i; break; }
    }
    if (_rb > 0)
    {
        var _head = string_delete(_txt, _rb, string_length(_txt) - _rb + 1);
        var _tail = string_delete(_txt, 1, _rb - 1);
        var _ht = string_trim(_head);
        var _sep = (string_char_at(_ht, string_length(_ht)) == "{") ? "" : ",";
        _out = _head + _sep + chr(10) + "  \"lang\": \"" + _code + "\"" + chr(10) + _tail;
    }
}
// ---- Self-heal: keep only the first duplicate lang key (the earliest version wrote a second one), at most 8 rounds so a slip cannot write N copies ----
var _dups = 0;
var _guard = 0;
while (_guard < 8)
{
    _guard += 1;
    var _i1 = string_pos("\"lang\"", _out);
    if (_i1 <= 0) break;
    var _j2 = string_pos("\"lang\"", string_delete(_out, 1, _i1 + 5));
    if (_j2 <= 0) break;
    var _i2 = _i1 + _j2 + 5;                                 // 1-based index of the second copy
    var _start = _i2;
    var _len = 6;                                            // Fallback: delete only the key name
    var _c2 = string_pos(":", string_delete(_out, 1, _i2 + 5));
    if (_c2 > 0)
    {
        var _ca = _i2 + _c2 + 5;                             // Index of the colon
        var _qa = string_pos("\"", string_delete(_out, 1, _ca));
        if (_qa > 0)
        {
            var _q1a = _ca + _qa;                            // Index of the opening quote
            var _q2a = string_pos("\"", string_delete(_out, 1, _q1a));
            if (_q2a > 0) _len = (_q1a + _q2a) - _i2 + 1;     // Up to the closing quote
        }
    }
    var _g = _i2 - 1;                                        // Eat preceding whitespace and one comma (the comma belongs to the second copy)
    while (_g >= 1)
    {
        var _ch = string_char_at(_out, _g);
        if (_ch == " " || _ch == chr(9) || _ch == chr(10) || _ch == chr(13)) { _g -= 1; continue; }
        if (_ch == ",") { _len = _len + (_i2 - _g); _start = _g; }
        break;
    }
    _out = string_delete(_out, _start, _len);
    _dups += 1;
}
if (_dups > 0) ntl_log("cfg", "config.json duplicate lang key removed: " + string(_dups));
if (string_length(_out) <= 0)
{
    // Neither copy exists: create a minimal config
    _out = "{" + chr(10) + "  \"lang\": \"" + _code + "\"" + chr(10) + "}";
}
var _ok = 0;
for (var _wi = 0; _wi < array_length(_paths); _wi += 1)
{
    if (ntl_config_write_text(_paths[_wi], _out)) _ok += 1;
}
if (_ok > 0)
{
    ntl_log("cfg", "config.json language written back: " + _code + " (" + string(_ok) + " copies)");
    return 1;
}
ntl_log("cfg", "config.json language write-back failed: " + _code);
return 0;
