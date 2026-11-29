/// ntl_heart_sprite() -- the sprite index of the "selection heart" in the official submenu.
/// ★ Why it must be resolved by name and not hard-coded: **the sprite index differs per chapter** --
///   chapter4 = 3695, chapter1 = 922 (mapping table in docs/MANAGE.md section 11.4).
///   the version hard-coding 3695 popped an error on real hardware in chapter1 (2026-09-27, user report):
///     ERROR in action number 1 of Draw Event for object obj_darkcontroller:
///     Trying to draw non-existing sprite.
///     at gml_Script_ntl_modmenu_page_draw
///   existing precedent of the same pitfall: ntl_font_big.gml / ntl_font_main.gml also resolve fonts by name
///   (the main font index changes with language; in a Japanese context mainbig becomes fnt_ja_mainbig).
/// Returns -1 = none found (the caller must be able to keep drawing without any sprite).
var _cands = ["spr_heart", "spr_heartsmall", "spr_heart_centered", "spr_heart_outline2"];
var _hit = -1;
for (var _i = 0; _i < array_length(_cands); _i += 1)
{
    var _s = asset_get_index(_cands[_i]);
    if (_s != -1 && sprite_exists(_s)) { _hit = _s; break; }
}

// One-shot diagnostic (written to dr-api.log): record the "name -> index" mapping,
// so the next time some chapter's index differs again, the log directly shows which number this chapter uses.
if (!variable_global_exists("ntl_heart_probe"))
{
    global.ntl_heart_probe = 1;
    try
    {
        var _d = "";
        for (var _j = 0; _j < array_length(_cands); _j += 1)
        {
            var _q = asset_get_index(_cands[_j]);
            if (_q != -1 && sprite_exists(_q))
                _d += _cands[_j] + "=" + string(_q) + "(" + string(sprite_get_width(_q)) + "x" + string(sprite_get_height(_q)) + ") ";
            else
                _d += _cands[_j] + "=(none) ";
        }
        var _nm = (_hit != -1) ? sprite_get_name(_hit) : "(none)";
        // Also record this frame's frame rate: room_speed should be 60 while the 60 FPS difference layer (mods/60fps_layer) is active.
        ntl_log("ui", "[Panel] Heart sprite resolution: " + _d + "⇒ chosen index=" + string(_hit) + " name=" + _nm
            + " room_speed=" + string(room_speed) + " fps=" + string(fps) + " fps_real=" + string(fps_real));
    }
    catch (_e) { ntl_log("ui", "[Panel] Heart sprite resolution probe exception: " + string(_e)); }
}
return _hit;
