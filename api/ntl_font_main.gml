/// ntl_font_main() -- font size for the game body text / description lines (main, EmSize 12, CJK glyphs patched in at deployment time).
/// The description line at the bottom of the second-level menu uses it: the vanilla line is a small font already, and mainbig would overflow the menu box width
/// (the description text contains long sentences like "this build actually loaded 0 (47 installed on disk).").
var _f = asset_get_index("fnt_main");
if (_f != -1 && font_exists(_f)) return _f;
if (variable_global_exists("font_map") && ds_map_exists(global.font_map, "main"))
{
    var _m = global.font_map[? "main"];
    if (font_exists(_m)) return _m;
}
return -1;
