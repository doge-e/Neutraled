/// ntl_sprite_replace(targetSpriteName, pngPath) - replace a sprite's image at run time
/// Lets mods "reskin" without redeploying
var _target = string(argument[0]);
var _png = string(argument[1]);

var _tidx = asset_get_index(_target);
if (_tidx < 0 || !sprite_exists(_tidx))
{
    ntl_log("res", "[Error] target sprite not found: " + _target);
    return 0;
}
var _newIdx = ntl_sprite_from_file(_png);
if (_newIdx < 0) return 0;

// Copy the new image's frames onto the target sprite (keeping the original sprite index, so every object referencing it is reskinned automatically)
var _w = sprite_get_width(_newIdx);
var _h = sprite_get_height(_newIdx);
var _frames = sprite_get_number(_newIdx);

try
{
    // The GM run time does not support modifying a sprite directly, but an instance can be given a different sprite_index
    // So this uses a "replacement registry": ntl_sprite_resolve lets objects look up the replaced sprite
    if (!variable_global_exists("ntl_sprite_swap")) global.ntl_sprite_swap = ds_map_create();
    ds_map_replace(global.ntl_sprite_swap, string(_tidx), _newIdx);
    ntl_log("res", "registered sprite replacement " + _target + " -> " + _png + " (" + string(_w) + "x" + string(_h) + ", " + string(_frames) + " frames)");
    return _newIdx;
}
catch (e) { ntl_log("res", "[Error] " + string(e)); return 0; }
