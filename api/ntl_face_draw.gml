/// ntl_face_draw(sprite, sub, x, y, xscale, yscale, rot, colour, alpha)
/// The Injector rewrites vanilla obj_face's draw_sprite_ext( to this; a hit in the replacement table swaps the image (the subimage becomes 0).
/// The replacement table is built by ntl_face_scan from Neutraled/faces/index.json:
///   key "spriteIndex#sub" = replace the given subimage; key "spriteIndex#-1" = replace the whole sprite.
/// Bare function-body form (see the comment in ntl_face_scan) -- writing it as a function wrapper makes it an empty shell that draws nothing.
var _spr = argument[0];
var _sub = argument[1];
var _x = argument[2];
var _y = argument[3];
var _xs = argument[4];
var _ys = argument[5];
var _rot = argument[6];
var _col = argument[7];
var _alpha = argument[8];

if (variable_global_exists("ntl_face_on") && global.ntl_face_on == 1)
{
    var _k = string(_spr) + "#" + string(_sub);
    if (ds_map_exists(global.ntl_face_swap, _k))
    {
        _spr = ds_map_find_value(global.ntl_face_swap, _k);
        _sub = 0;
    }
    else
    {
        var _ka = string(_spr) + "#-1";
        if (ds_map_exists(global.ntl_face_swap, _ka))
        {
            _spr = ds_map_find_value(global.ntl_face_swap, _ka);
            if (_sub >= sprite_get_number(_spr)) _sub = 0;
        }
    }
}
draw_sprite_ext(_spr, _sub, _x, _y, _xs, _ys, _rot, _col, _alpha);
