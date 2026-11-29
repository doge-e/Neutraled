/// ntl_modmenu_page_draw(xx, yy) -- drawing for the Mod Settings page (submenu 51): written after the game's own submenu
/// Reference implementation: the submenu 50 "MOD SETTINGS" page of mods/deltarune_60_fps (BadArtAdventure) --
///   row height 35, label column _xPos, value column _selectXPos, selection uses the official heart sprite (resolved by name, y = yy+160+row*35),
///   5 visible rows, separator line at yy+330, description line at yy+340.
/// ★ Differences from the reference implementation (user requirement):
///   - font is the game's own mainbig (EmSize 24, CJK glyphs patched in at deploy time), no longer switching to ntl_font_cjk (only half the size);
///   - description line uses the game body font main (EmSize 12);
///   - the scroll hint became a **real scrollbar** (the reference page only has up/down triangles);
///   - official assets are not stretched: the menu box keeps its vanilla height (we do not draw the box; the official Draw draws it).
/// ★ Long-text handling (user feedback "long text is not handled in mod settings, you cannot tell which mod a setting belongs to"):
///   - label and value columns both have widths; overflow is always truncated by ntl_text_fit + "..." (it used to be a bare draw_text, pressing into the next column,
///     and even punching through the panel's right border -- the chapter view / mod view screenshots are hard evidence);
///   - group header rows (kind 1) are drawn gray with no value; mod items (kind 2) are indented one level;
///   - the top-right corner shows "current / total"; for a truncated row the **full name is echoed to the description line** (truncation loses no information);
///   - the description line goes through ntl_text_fit_lines(..., 470, 3), so even a long description never draws outside the menu box.
/// Injected by the builder into obj_darkcontroller's Draw (builder/Injector.cs).
/// ★ Draw state (font/color/alignment/alpha/texture filtering) must be fully saved and restored, otherwise it bleeds into whatever UI is drawn afterwards.
if (!variable_global_exists("submenu") || global.submenu != 51) return 0;
if (!variable_global_exists("submenucoord")) return 0;

var _xx = argument[0];
var _yy = argument[1];
var _view = variable_global_exists("ntl_modmenu_view") ? string(global.ntl_modmenu_view) : "main";
var _slot = ntl_modmenu_slot(_view);
if (array_length(global.submenucoord) <= _slot) global.submenucoord[_slot] = 0;   // vanilla only initializes 0..35 (for i<36 in Create); we add 51+ ourselves
var _n = ntl_modmenu_count();
var _coord = real(global.submenucoord[_slot]);
if (_n <= 0)
{
    _n = 0;
    _coord = 0;
}
else
{
    if (_coord < 0) _coord = 0;
    if (_coord >= _n) _coord = _n - 1;
}
global.submenucoord[_slot] = _coord;      // clamp and write back (same as the game's own approach)

// the same column positions as the official CONFIG page (Draw lines 58-60)
var _xPos = (global.lang == "en") ? (_xx + 170) : (_xx + 150);
var _heartXPos = (global.lang == "en") ? (_xx + 145) : (_xx + 125);
var _selectXPos = (global.lang == "ja" && global.is_console) ? (_xx + 385) : (_xx + 430);
var _VIS = 5;
var _scroll = (_coord >= _VIS) ? (_coord - (_VIS - 1)) : 0;

// column widths: label column [_xPos, _selectXPos-16], value column [_selectXPos, _xx+556], 16px gap on the right
var _indent = 18;
var _labMaxW = _selectXPos - _xPos - 16;
var _valMaxW = (_xx + 556) - _selectXPos;
var _groupMaxW = (_xx + 556) - _xPos;

var _ofont = draw_get_font();
var _ocol = draw_get_color();
var _oalpha = draw_get_alpha();
var _oha = draw_get_halign();
var _ova = draw_get_valign();

var _big = ntl_font_big();
var _main = ntl_font_main();
if (_big == -1) _big = _ofont;
if (_main == -1) _main = _ofont;

draw_set_halign(fa_left);
draw_set_valign(fa_top);
draw_set_alpha(1);
draw_set_color(c_white);

// title: same position and drawing as the official CONFIG title
draw_set_font(_big);
draw_set_halign(fa_center);
draw_text(_xx + 320, _yy + 100, ntl_t("menu.page_title"));
draw_set_halign(fa_left);

// top-right "current / total": see at a glance how many items remain in a long list
if (_n > 0)
{
    draw_set_font(_main);
    draw_set_halign(fa_right);
    draw_set_color(8421504);
    draw_text(_xx + 556, _yy + 100, string(_coord + 1) + " / " + string(_n));
    draw_set_halign(fa_left);
    draw_set_color(c_white);
}

// Row
draw_set_font(_big);
for (var _i = 0; _i < _VIS; _i += 1)
{
    var _row = _scroll + _i;
    if (_row >= _n) break;
    var _d = ntl_modmenu_row(_row);
    if (array_length(_d) < 3) break;
    var _lab = string(_d[0]);
    var _val = string(_d[1]);
    var _dim = (array_length(_d) > 3) ? real(_d[3]) : 0;
    var _kind = (array_length(_d) > 4) ? real(_d[4]) : 0;
    var _y = _yy + 150 + (_i * 35);
    if (_kind == 1)
    {
        // group header (e.g. "[60fps_layer]"): layout only, gray, no value, no heart, and the cursor skips it
        draw_set_color(8421504);
        draw_text(_xPos, _y, ntl_text_fit(_lab, _groupMaxW));
    }
    else
    {
        draw_set_color((_dim == 1) ? 8421504 : c_white);     // 8421504 = c_gray: unavailable items (the official page draws unavailable items this way too)
        var _lx = (_kind == 2) ? (_xPos + _indent) : _xPos;  // mod items are indented one level, distinguishing them from built-in rows
        var _lw = (_kind == 2) ? (_labMaxW - _indent) : _labMaxW;
        draw_text(_lx, _y, ntl_text_fit(_lab, _lw));
        if (string_length(_val) > 0) draw_text(_selectXPos, _y, ntl_text_fit(_val, _valMaxW));
    }
}

// selection heart (official y formula; the sprite is **resolved by name** -- the index differs per chapter, see ntl_heart_sprite.gml)
var _hsp = ntl_heart_sprite();
var _hy = _yy + 160 + ((_coord - _scroll) * 35);
var _hkind = 0;
if (_n > 0)
{
    var _hd = ntl_modmenu_row(_coord);
    if (array_length(_hd) > 4) _hkind = real(_hd[4]);
}
draw_set_color(c_white);
if (_hkind == 1)
{
    // group header: no heart (it is not selectable)
}
else if (_hsp != -1 && sprite_exists(_hsp))
{
    draw_sprite(_hsp, 0, _heartXPos, _hy);
}
else
{
    // fallback: it must still draw when no heart sprite is found at all; never again raise Trying to draw non-existing sprite
    draw_set_color(c_red);
    draw_rectangle(_heartXPos, _hy, _heartXPos + 16, _hy + 16, false);
    draw_set_color(c_white);
}

// scrollbar (user requirement: do not stretch the window, use a scrollbar to fit more content)
if (_n > _VIS)
{
    var _bx = _xx + 566;
    var _by0 = _yy + 150;
    var _by1 = _yy + 310;
    draw_set_color(8421504);
    draw_rectangle(_bx, _by0, _bx + 5, _by1, false);
    var _bh = (_by1 - _by0) * (_VIS / _n);
    var _bmax = _n - _VIS;
    var _bt = _by0 + ((_by1 - _by0) - _bh) * ((_bmax > 0) ? (_scroll / _bmax) : 0);
    draw_set_color(c_white);
    draw_rectangle(_bx, _bt, _bx + 5, _bt + _bh, false);
    draw_set_color(c_white);
}

// separator + description line (official positions yy+330 / yy+340, inside the menu box)
draw_line(_xx + 90, _yy + 330, _xx + 560, _yy + 330);

// description line: message if present (yellow) > current row's description > key hint (white)
// ★ When the current row's label/value is truncated, echo the **full name** to the description line ("truncation" is layout only; information must not be lost)
var _desc = "";
var _curLab = "";
var _curCut = 0;
if (_n > 0)
{
    var _dd = ntl_modmenu_row(_coord);
    if (array_length(_dd) > 2)
    {
        _desc = string(_dd[2]);
        _curLab = string(_dd[0]);
        var _ck = (array_length(_dd) > 4) ? real(_dd[4]) : 0;
        var _cw = (_ck == 2) ? (_labMaxW - _indent) : ((_ck == 1) ? _groupMaxW : _labMaxW);
        if (ntl_text_fit(_curLab, _cw) != _curLab) _curCut = 1;
    }
}
var _msg = variable_global_exists("ntl_modmenu_msg") ? string(global.ntl_modmenu_msg) : "";
var _txt = "";
if (string_length(_msg) > 0) _txt = _msg;
else if (_curCut == 1) _txt = (string_length(_desc) > 0) ? (_curLab + "  -  " + _desc) : _curLab;
else if (string_length(_desc) > 0) _txt = _desc;
else _txt = ntl_t("menu.keys");
draw_set_font(_main);
draw_set_color((string_length(_msg) > 0) ? c_yellow : c_white);
draw_text_ext(_xx + 90, _yy + 340, ntl_text_fit_lines(_txt, 470, 3), 18, 470);

draw_set_font(_ofont);
draw_set_color(_ocol);
draw_set_alpha(_oalpha);
draw_set_halign(_oha);
draw_set_valign(_ova);
return 1;
