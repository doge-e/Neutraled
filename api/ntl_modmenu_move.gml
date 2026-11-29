/// ntl_modmenu_move(coord, dir) -- cursor movement: skip group headers, wrap at both ends
/// dir > 0 moves down, dir < 0 moves up. If the whole screen is unselectable (theoretically impossible), return as-is; never loop forever.
var _c = real(argument[0]);
var _dir = (real(argument[1]) >= 0) ? 1 : -1;
var _n = ntl_modmenu_count();
if (_n <= 0) return 0;
var _i = _c;
for (var _s = 0; _s < _n; _s += 1)
{
    _i = (((_i + _dir) mod _n) + _n) mod _n;
    if (ntl_modmenu_selectable(_i)) return _i;
}
return _c;
