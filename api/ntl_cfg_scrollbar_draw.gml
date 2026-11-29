/// ntl_cfg_scrollbar_draw(xx, yy) -- the scrollbar on the right of the CONFIG page (8 items / 7 rows visible).
/// The official submenu has no scrollbar; the user asked to "not resize the window, use a scrollbar to fit more content".
/// Track = visible row range (yy+150 ... yy+384); thumb length/position come from visible / total and the window start.
/// Always drawn (not "appears only after scrolling"): let the player see at a glance that there is more below (the 8th item, Back).
if (!variable_global_exists("submenu")) return 0;
var _x = argument[0] + 572;      // right side inside the box (the official fill area is xx+60 ... xx+580)
var _y0 = argument[1] + 150;
var _y1 = argument[1] + 384;
var _total = 8;
var _vis = 7;
var _off = ntl_cfg_scroll();

var _ocol = draw_get_color();
var _oalpha = draw_get_alpha();
draw_set_alpha(1);

// track
draw_set_color(8421504);
draw_rectangle(_x, _y0, _x + 4, _y1, false);

// thumb
var _h = (_y1 - _y0) * (_vis / _total);
var _ty = _y0 + ((_y1 - _y0) - _h) * (_off / (_total - _vis));
draw_set_color(c_white);
draw_rectangle(_x, _ty, _x + 4, _ty + _h, false);

draw_set_color(_ocol);
draw_set_alpha(_oalpha);
return 1;
