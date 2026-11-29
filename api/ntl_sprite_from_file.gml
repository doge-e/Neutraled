/// ntl_sprite_from_file(path) -- create a sprite from a PNG file at run time (no redeploy needed)
/// returns the sprite index, -1 on failure
var _p = string(argument[0]);
if (!file_exists(_p))
{
    ntl_log("res", "[Error] File not found: " + _p);
    return -1;
}
var _idx = -1;
try { _idx = sprite_add(_p, 1, false, false, 0, 0); }
catch (e) { ntl_log("res", "[Error] sprite_add failed: " + string(e)); return -1; }
if (_idx >= 0)
{
    ntl_log("res", "Loaded sprite " + _p + " -> index " + string(_idx));
    try { ntl_res_track("sprite", _idx, _p); } catch (e) { ntl_log("res", "[ntl] ntl_sprite_from_file.gml:15 ntl_res_track failed: " + string(e)); }   // ★ F5: register it so leaks are detected
}
return _idx;
