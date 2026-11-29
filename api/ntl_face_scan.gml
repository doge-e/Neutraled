/// ntl_face_scan() -- read Neutraled/faces/index.json, load and register each replacement image. Returns the number of successes.
/// Idempotent: repeated calls clear the old table first (hot reload / console commands rely on this to refresh).
/// Note: this file is in "bare function body" form (no function wrapper, parameters via argument[]) --
///   that is the convention of Neutraled's api directory; writing function xxx() {...} takes UTMT's function definition path,
///   which after injection becomes an empty-shell script (the call returns 0, the body never runs) -- on hardware this showed as "faces not drawn, no error either".
var _dir = program_directory + "Neutraled/faces/";
var _idx = _dir + "index.json";

if (!variable_global_exists("ntl_face_swap")) global.ntl_face_swap = ds_map_create();
ds_map_clear(global.ntl_face_swap);
global.ntl_face_on = 0;

if (!file_exists(_idx))
{
    ntl_log("res", "[Face] Missing " + _idx + " (skipping custom faces)");
    return 0;
}

var _j = undefined;
try { _j = json_parse(ntl_face_read(_idx)); } catch (e)
{
    ntl_log("res", "[Face] index.json parse failed: " + string(e));
    return 0;
}
if (_j == undefined || !variable_struct_exists(_j, "swaps")) return 0;

var _list = variable_struct_get(_j, "swaps");
var _n = 0;
for (var _i = 0; _i < array_length(_list); _i += 1)
{
    var _it = _list[_i];
    if (_it == undefined) continue;
    var _name = variable_struct_exists(_it, "sprite") ? string(variable_struct_get(_it, "sprite")) : "";
    var _sub  = variable_struct_exists(_it, "sub") ? real(variable_struct_get(_it, "sub")) : -1;
    var _file = variable_struct_exists(_it, "file") ? string(variable_struct_get(_it, "file")) : "";
    if (_name == "" || _file == "") continue;

    var _spr = asset_get_index(_name);
    if (_spr < 0 || !sprite_exists(_spr))
    {
        ntl_log("res", "[Face] This chapter has no sprite " + _name + " (skipping " + _file + ")");
        continue;
    }
    var _p = _dir + _file;
    if (!file_exists(_p))
    {
        ntl_log("res", "[Face] Missing image " + _p);
        continue;
    }
    var _new = ntl_sprite_from_file(_p);
    if (_new < 0) continue;
    // Align the origin to the source image so the drawing is not offset
    try { sprite_set_offset(_new, sprite_get_xoffset(_spr), sprite_get_yoffset(_spr)); } catch (e) {}
    ds_map_replace(global.ntl_face_swap, string(_spr) + "#" + string(_sub), _new);
    _n += 1;
}
global.ntl_face_on = (_n > 0) ? 1 : 0;
ntl_log("res", "[Face] Loaded " + string(_n) + " custom faces (" + _dir + ")");
return _n;
