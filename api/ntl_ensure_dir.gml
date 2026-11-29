/// ntl_ensure_dir(path) - make sure the directory containing the path exists (GM does not create directories automatically)
/// Either a file path or a directory path works: the last segment is stripped only when it "looks like a file"
var _p = string(argument[0]);
if (_p == "") return 0;

// Normalize to /
_p = string_replace_all(_p, chr(92), "/");

// If the last segment contains ".", treat it as a file and take the directory part before it
var _lastSlash = 0;
for (var _i = string_length(_p); _i >= 1; _i -= 1)
{
    if (string_copy(_p, _i, 1) == "/") { _lastSlash = _i; break; }
}
if (_lastSlash > 0)
{
    var _tail = string_delete(_p, 1, _lastSlash);
    if (string_pos(".", _tail) > 0) _p = string_delete(_p, _lastSlash, string_length(_p));
}

if (_p == "" || string_length(_p) <= 3) return 0;
if (directory_exists(_p)) return 1;

// Create one level at a time (GM's directory_create cannot create several levels at once)
var _acc = "";
var _i2 = 1;
while (_i2 <= string_length(_p))
{
    var _c = string_copy(_p, _i2, 1);
    _acc += _c;
    if (_c == "/" && string_length(_acc) > 3)
    {
        if (!directory_exists(_acc)) { try { directory_create(_acc); } catch (e) { ntl_log("fs", "[ntl] ntl_ensure_dir.gml:33 directory_create failed: " + string(_acc) + " / " + string(e)); } }
    }
    _i2 += 1;
}
if (!directory_exists(_p)) { try { directory_create(_p); } catch (e) { ntl_log("fs", "[ntl] ntl_ensure_dir.gml:37 directory_create failed: " + string(_p) + " / " + string(e)); } }
return (directory_exists(_p)) ? 1 : 0;
