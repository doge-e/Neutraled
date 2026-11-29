/// ntl_root_draw() -- top-level chapter selector screen (overrides the official UI)
if (ntl_is_root() != 1) return 0;          // ★ never draw this inside a chapter (otherwise it covers the save screen)
var _sel_obj = asset_get_index("obj_CHAPTER_SELECT");
if (_sel_obj < 0) return 0;
// the official object is disabled by us (non-destructive takeover) -> do not rely on its instances
if (global.ntl_ch_loaded != 1) return 0;

// ★★ sizes must be split into two groups and **must not be mixed** (2026-09-30 fix F-7: t24 on-device acceptance failed check ③ visibility):
//   ① layout size _W/_H = display_get_gui_width()/height(). This function is called from the Draw GUI event
//      (api/events/Draw_64.gml:3), so every draw_text coordinate lives in GUI space; before t23 it used
//      exactly this group (var _W/_H of git show HEAD:api/ntl_root_draw.gml, see the reference copy),
//      and on a real device at 1280x972 window / 640x480 GUI the page number, footer, toast and exit confirmation are all visible.
//      the console screen api/ntl_console_draw.gml:2,4 also uses GUI sizes, a precedent for the same space.
//   ② background size _BW/_BH = max(gui, window). The black backdrop must cover the **whole window**: when GUI and window aspect ratios differ,
//      the official picture leaks out around the edges (user measured ~8px on each side at a 1296x999 window; buttons of the official save/file-select screen
//      show through the gap = "save screen buttons misplaced"). t24 ④ verified, must not regress.
//   ⚠ t23 merged both groups into one var _W = max(...) ⇒ page number (_W-150), footer (_H-40/-22/-58),
//      toast (_H-116), exit confirmation (_H-96) and match count (560,_H-22) were all drawn outside the window (t24 ③ fail).
var _W = display_get_gui_width();
var _H = display_get_gui_height();
var _BW = max(_W, window_get_width());
var _BH = max(_H, window_get_height());

// background (covers the official screen): use _BW/_BH; the excess is clipped by the window, better too much than too little
draw_set_alpha(1);
draw_set_color(c_black);
draw_rectangle(0, 0, _BW, _BH, false);

// font: ★ must use the Neutraled CJK font
//   (the game main font fnt_main has only 96 ASCII glyphs, so Chinese **cannot be drawn at all** -- this is
//     the root cause of "the chapter selector has no Chinese"; the old comment here claimed "CJK included", which it was not)
var _font = asset_get_index("ntl_font_cjk");
if (_font == -1) _font = asset_get_index("fnt_main");
if (_font == -1) _font = 8;
draw_set_font(_font);
// disable texture filtering: linear filtering blurs pixel fonts, and letter spacing looks uneven at non-integer scale
gpu_set_texfilter(false);
draw_set_halign(fa_left);
draw_set_valign(fa_top);

// title
draw_set_color(c_yellow);
draw_text(24, 14, ntl_t("root.title"));
draw_set_color(c_white);
var _pages = ntl_root_pages();
draw_text(_W - 150, 14, ntl_ts("root.page", [string(global.ntl_ch_page + 1), string(_pages)]));

// search box
if (global.ntl_ch_search_mode == 1)
{
    draw_set_color(c_lime);
    draw_text(24, 40, ntl_ts("root.search", [global.ntl_ch_search]));
}
else
{
    draw_set_color(c_gray);
    draw_text(24, 40, ntl_t("root.search_hint"));
}

// list
var _items = ntl_root_page_items(global.ntl_ch_page);
var _y = 76;
for (var _k = 0; _k < 7; _k += 1)
{
    var _idx = _items[_k];
    var _slot = global.ntl_ch_page * 7 + _k + 1;  // list index (1-based, for display)
    var _selected = (_k == global.ntl_ch_sel);

    if (_idx < 0)
    {
        // empty chapter (greyed out like the official chapters 6/7)
        draw_set_color(c_dkgray);
        draw_text(40, _y, string(_slot) + "  --");   // empty slot (no content)
    }
    else
    {
        var _m = global.ntl_ch[_idx];
        var _name = ds_map_find_value(_m, "name");
        var _kind = ds_map_find_value(_m, "kind");
        var _src = ds_map_find_value(_m, "source");
        var _auth = ds_map_find_value(_m, "author");
        var _en = ds_map_find_value(_m, "enabled");
        var _order = real(ds_map_find_value(_m, "order"));

        var _label = "Chapter " + string(_order);
        if (_kind == "patch") _label += ntl_t("root.tag_patch");
        else if (_kind == "timeline") _label += ntl_t("root.tag_timeline");
        else if (_kind == "external") _label += ntl_t("root.tag_external");

        var _line = _label + "   " + _name;
        if (_kind != "official" && string_length(_src) > 0)
            _line += "   —  " + _src + " (" + _auth + ")";

        if (_en != 1)
        {
            draw_set_color(c_dkgray);
            _line += ntl_t("root.no_content");
        }
        else if (_selected)
        {
            draw_set_color(c_yellow);
        }
        // colour when unselected: official=white, modified official=cyan, timeline=magenta, **external chapter=white** (user feedback: an external chapter should not be purple,
        //   it should be white like the other unselected entries; it is now distinguished by the text tag [ext], consistent with [mod]/[tl])
        else if (_kind == "official") draw_set_color(c_white);
        else if (_kind == "external") draw_set_color(c_white);
        else if (_kind == "patch") draw_set_color(c_aqua);
        else draw_set_color(c_fuchsia);

        // selection indicator: use the vanilla heart sprite (spr_heartsmall / spr_heart), no longer the "→" character
        //   -- user m10740: vanilla chapter/save select uses a heart, an arrow does not match the vanilla design.
        //   vertical centring: the font line height and the sprite height differ, so centre by line height; fall back to the old arrow when the sprite is missing.
        if (_selected)
        {
            // prefer spr_heart (16x16, the native vanilla heart size, drawn 1:1); spr_heartsmall is only 9x9,
            //   scaling it up to 16px blurs (measured: the pixel heart gets stretched), so it is only a fallback.
            var _hsp = asset_get_index("spr_heart");
            if (_hsp == -1) _hsp = asset_get_index("spr_heartsmall");
            if (_hsp != -1)
            {
                // size: the vanilla menu heart is about 16px; text starts at x=40, so only x=24..40 (16px) is available,
                //   hence a fixed scale to 16px height (not scaled by font line height, which would cover the Chapter text -- measured).
                var _hh = sprite_get_height(_hsp);
                var _fh = string_height("A");
                var _hs = (_hh > 0) ? (16 / _hh) : 1;
                // x=21: the heart is 16px wide and ends at 37 ⇒ a 3px gap to the text at x=40 (x=24 would touch "Ch")
                draw_sprite_ext(_hsp, 0, 21, _y + (_fh - 16) * 0.5, _hs, _hs, 0, c_white, 1);
            }
            else draw_text(24, _y, "→");
        }
        draw_text(40, _y, _line);
    }
    _y += 34;
}

// bottom hint
draw_set_color(c_gray);
draw_text(24, _H - 40, ntl_t("root.keys"));
// tell the player how to open the console (previously the screen gave no hint at all)
draw_set_color(c_lime);
draw_text(24, _H - 22, ntl_t("root.footer"));
// language / quit hint (user request: the chapter selector must have a language setting and a quit-game key)
draw_set_color(c_gray);
draw_text(24, _H - 58, ntl_t("root.keys2"));
// transient hint (language switched / language unavailable)
if (variable_global_exists("ntl_root_toast") && string_length(string(global.ntl_root_toast)) > 0 && global.ntl_root_toast_frames > 0)
{
    global.ntl_root_toast_frames -= 1;
    // ★ y must be offset from the exit confirmation (_H - 96), otherwise both lines appear at once and overlap (measured: the two texts drew into each other)
    draw_set_color(c_yellow);
    draw_text(24, _H - 116, string(global.ntl_root_toast));
    if (global.ntl_root_toast_frames <= 0) global.ntl_root_toast = "";
}
// exit confirmation / quitting
// ★ t35 F5② (t30 on-device ③: two consecutive screenshots had the same hash, nothing visible on screen): it used to be **red text on black**,
//   with very low contrast; now it is "solid c_red bar + c_black text", the text y is still _H - 96 (position unchanged).
//   geometry (layout uses only display_get_gui_*): bar y = (_H-96)-2 .. (_H-96)+20 ⇒ 382..404 at GUI 480;
//   the toast above ends its ink at ≈382 (_H-116+18), root.keys2 below starts at 422 ⇒ the three bands never overlap.
var _qtext = "";
if (variable_global_exists("ntl_quit_pending") && global.ntl_quit_pending > 0)
{
    _qtext = ntl_t("root.quit.bye");
}
else if (variable_global_exists("ntl_quit_armed") && global.ntl_quit_armed == 1)
{
    _qtext = ntl_t("root.quit.confirm");
}
if (string_length(_qtext) > 0)
{
    // ★ t36 F-2/F-3 (1.0.1): ① the lower clamp is folded into max(24, ...) -- previously it was clamped only after min, so with a tiny _W the right end landed inside/outside the text;
    //   ② the bar height is derived from string_height -- it used to be hard-coded 22px (= LineHeight 18 + 2 top and bottom), which no longer fits once the font pack changes.
    var _qx1 = max(24, min(18 + string_width(_qtext) + 12, _W - 8));   // leave 8px on the right, never cross the GUI edge
    var _qy = _H - 96;
    var _qh = string_height(_qtext);
    draw_set_color(c_red);
    draw_rectangle(18, _qy - 2, _qx1, _qy + _qh + 2, false);
    draw_set_color(c_black);
    draw_text(24, _qy, _qtext);
    draw_set_color(c_white);
}
var _cnt = array_length(global.ntl_ch_filtered);
if (string_length(global.ntl_ch_search) > 0)
{
    // ★ t35 F2 (t32 review F3: two-digit English strings cross the GUI right edge): it used to be a fixed x = 560.
    //   measured with the font (sum of Shift in fonts/ntl_font_cjk.json, EmSize=12, scale≈2.0 at a 640px wide window):
    //   "matching 3 items"=59 ⇒ right end 619; "matching 10 items"=68 ⇒ 628; "matching 100 items"=77 ⇒ 637;
    //   "3 matches"=79 ⇒ 639; "10 matches"=88 ⇒ **648 (over 640)**; "100 matches"=97 ⇒ 657.
    //   formula _mx = min(560, _W - string_width(text) - 8): both Chinese cases stay 560 (no regression),
    //   the two-digit English case 640-88-8 = 544 ⇒ right end 632 (8px margin left over).
    var _mtxt = ntl_ts("root.match", [string(_cnt)]);
    var _mx = max(24, min(560, _W - string_width(_mtxt) - 8));   // ★ t36 F-2: same as _qx1, the clamps are folded into one expression
    draw_set_color(c_gray);
    draw_text(_mx, _H - 22, _mtxt);
}
return 1;
