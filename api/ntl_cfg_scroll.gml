/// ntl_cfg_scroll() -- the current row-window start of the settings (CONFIG) page (0 or 1).
/// vanilla 7 entries + our "Mod settings" = 8 entries; the visible window is 7 rows (y = yy+150 ... yy+360, row height 35).
/// ★ Explicit user requirement "do not stretch the settings window; a scrollbar may be used to fit more content" =>
///   the menu box returns to its vanilla height (langopt([90,410,420],[85,412,422])), and the extra row is accommodated by scrolling:
///   when the cursor is on entry 8 (Back) the window shifts down one row, and entry 1 (Master Volume) gives way.
var _c = 0;
if (variable_global_exists("submenucoord") && array_length(global.submenucoord) > 30)
{
    _c = real(global.submenucoord[30]);
}
var _off = _c - 6;
if (_off < 0) _off = 0;
if (_off > 1) _off = 1;
return _off;
