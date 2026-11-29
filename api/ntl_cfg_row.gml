/// ntl_cfg_row(k) -- for CONFIG page row k set "should it be drawn" (returns 1/0 and writes draw_set_alpha).
/// rows outside the window must be **fully transparent**: row 0 lands at yy+115 and covers the "CONFIG" title,
/// row 7 (Back) is drawn at yy+395 when the window is not scrolled (past the vanilla frame bottom at yy+410).
/// must be called before drawing every row (including the value column), otherwise scrolling shows "ghost rows".
/// ⚠ pitfall: `var _k = argument[0];` was missing here ⇒ a run time Code Error
///   "Variable obj_darkcontroller._k not set before reading it" (the on-device nat-13 crashed on the CONFIG page on the first try).
var _k = argument[0];
var _off = ntl_cfg_scroll();
var _vis = (_k >= _off && _k < _off + 7) ? 1 : 0;
draw_set_alpha(_vis);
return _vis;
