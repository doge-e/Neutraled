/// ntl_face_draw(sprite, sub, x, y, xscale, yscale, rot, colour, alpha)
/// 原版 obj_face 的 draw_sprite_ext( 被 Injector 改写成这个；命中替换表就换图（子图归 0）。
/// 替换表由 ntl_face_scan 按 Neutraled/faces/index.json 建好：
///   键 "spriteIndex#sub" = 指定子图替换；键 "spriteIndex#-1" = 整张替换。
/// 裸函数体形式（见 ntl_face_scan 的注释）—— 写成 function 包裹会变成空壳、什么都不画。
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
