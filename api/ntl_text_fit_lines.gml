/// ntl_text_fit_lines(text, w, maxlines) -- multi-line fit for the description area: if the wrapped height exceeds maxlines, cut the tail and append "..."
/// Why it is needed: the description area uses draw_text_ext(x, y, txt, 18, 470) -- it wraps automatically but has **no line cap**,
/// so a long description (e.g. an echo with the full mod name) draws text outside the menu box.
/// This converges on the "real height after wrapping" so it always fits in the description area.
/// Must be called after draw_set_font(description line font). maxlines < 1 is treated as 1 line; w <= 0 means no limit.
var _s = string(argument[0]);
var _w = real(argument[1]);
var _max = real(argument[2]);
if (_max < 1) _max = 1;
if (_w <= 0) return _s;
var _lh = 18;                                    // Line spacing, must match sep in draw_text_ext
var _lim = _lh * _max;
if (string_height_ext(_s, _lh, _w) <= _lim) return _s;
var _ell = "...";
var _n = string_length(_s);
var _guard = 0;
while (_n > 0 && _guard < 500)                   // guard: no infinite loop even with an extreme font
{
    _guard += 1;
    _n -= 2;                                     // Back off two characters each time for fast convergence; what remains is always the beginning (most informative)
    if (_n < 1) _n = 0;
    var _t = string_copy(_s, 1, _n);
    if (_n > 0) _t += _ell;
    if (string_height_ext(_t, _lh, _w) <= _lim) return _t;
}
return _ell;
