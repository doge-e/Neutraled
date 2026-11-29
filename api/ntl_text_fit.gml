/// ntl_text_fit(text, maxw) -- single-line width fit: if the width exceeds maxw, truncate by characters and append "..." to the tail
/// Why it is needed: the panel's label and value columns have fixed widths, while draw_text has no width limit --
/// a long name runs straight into the next column (the user's screenshot: in the chapter view "Chapter 1 The Beginning" and "official" pile up together,
/// and in the mod view "deltarune_but_it_s__percentage___color" pokes through the panel's right border).
/// Must be called after draw_set_font(the font to use). maxw <= 0 = no limit, return as-is.
var _s = string(argument[0]);
var _w = real(argument[1]);
if (_w <= 0) return _s;
if (string_width(_s) <= _w) return _s;
var _ell = "...";                                // Pure ASCII: the font only guarantees ASCII (95 glyphs) plus the CJK added by the localization; U+2026 is not necessarily present.
var _ew = string_width(_ell);
var _n = string_length(_s);
while (_n > 0)
{
    var _t = string_copy(_s, 1, _n);             // Back off one character at a time: with mixed CJK/ASCII only a width-based calculation is accurate
    if (string_width(_t) + _ew <= _w) return _t + _ell;
    _n -= 1;
}
return _ell;
