/// ntl_font_big() - the "official menu font size" font our UI needs (mainbig, EmSize 24).
/// Why not ntl_font_cjk: that is the built-in font pack (EmSize 12), only half the official menu font size
/// ⇒ users reported "the mod settings and its submenus use far too small a font". At deploy time FontMerge has already merged
/// CJK glyphs into fnt_mainbig/fnt_main, so drawing Chinese with the game's own font already gives the official size.
/// Use asset_get_index(name) instead of a hard-coded index: the main font index changes with the game language (in a Japanese context
/// font_map's mainbig becomes fnt_ja_mainbig, which lacks our glyphs), so taking it by name is the stable way.
var _f = asset_get_index("fnt_mainbig");
if (_f != -1 && font_exists(_f)) return _f;
if (variable_global_exists("font_map") && ds_map_exists(global.font_map, "mainbig"))
{
    var _m = global.font_map[? "mainbig"];
    if (font_exists(_m)) return _m;
}
return -1;
