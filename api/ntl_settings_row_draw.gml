/// ntl_settings_row_draw(x, selx, y) -- draw the "Mod settings" row inside the game's own settings menu
/// ★ Position and style follow mods/deltarune_60_fps' "Mod Settings" exactly: the entry row is inserted at vanilla row 6,
///   and vanilla "Return to Title" / "Back" are shifted down one row by the builder (see builder/Injector.cs 2.6 / 2.9).
/// ★ We do not draw the selection heart: the official heart formula y = yy+160+(coord-scroll)*35 lands exactly on this row when coord is 5.
/// Font: now the game's own mainbig (EmSize 24, CJK glyphs added at deploy time by FontMerge) --
///   the same size as the official rows above and below. The old version switched to ntl_font_cjk (EmSize 12, only half the size) as soon as any non-ASCII appeared,
///   which is exactly what the user's report "the mod settings and its submenus use too small a font" was about.
/// ★ The draw state must be fully saved/restored: missing the colour tints the game's cursor heart yellow (hit on real hardware).
if (!variable_global_exists("submenu") || global.submenu != 30) return 0;
if (!variable_global_exists("submenucoord")) return 0;

// ★ Diagnostics: this row really got drawn => the player is on the settings page (the real-hardware test bot reads its state from this line)
if (!variable_global_exists("ntl_cfg_page_seen")) {
    global.ntl_cfg_page_seen = 1;
    ntl_log("menu", "[Settings page] entered: our row has been drawn (submenu=30 coord30=" +
        string(global.submenucoord[30]) + ")");
}

var _x = argument[0];
var _selx = argument[1];
var _y = argument[2];

var _ofont = draw_get_font();
var _ocol = draw_get_color();
var _oalpha = draw_get_alpha();
var _oha = draw_get_halign();
var _ova = draw_get_valign();

var _label = ntl_t("set.row");
// ★ The right column shows the "loaded" count: the number of mods this build actually loaded; if mods.json cannot be read it falls back to the "installed" count
var _loaded = ntl_modmenu_loaded_count();
var _value = ntl_ts("set.value", [string(_loaded >= 0 ? _loaded : ntl_modmenu_modcount())]);

draw_set_halign(fa_left);
draw_set_valign(fa_top);
draw_set_alpha(1);
var _f = ntl_font_big();
if (_f != -1) draw_set_font(_f);
draw_set_color(c_white);
draw_text(_x, _y, _label);
draw_text(_selx, _y, _value);

draw_set_font(_ofont);
draw_set_color(_ocol);
draw_set_alpha(_oalpha);
draw_set_halign(_oha);
draw_set_valign(_ova);
return 1;
