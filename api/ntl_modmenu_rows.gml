/// ntl_modmenu_rows() -- the complete row list for the current view (**single source**: drawing / input / counting all read it)
/// Each row = [label, value, desc, grayed, kind, action]:
///   kind   0 = normal item (selectable)  1 = group header (layout only, cursor skips it)  2 = mod item (selectable normal item, indented one level)
///   action what the main view does on Z:
///          "chapters" / "mods" / "lang" / "deploy" / "close" = built-in panel actions
///          "script:<script name>" = a switch a mod registered with ntl_menu_add (runs that script)
///          "" = no action (group header)
///          Input for sub-views (chapters/mods/langs) is handled by their own key branches; this stays "" for them all.
/// ★ Fix for the user report "cannot tell which mod a setting belongs to": mod items are no longer mixed in with built-in rows,
///   but inserted under the group header "── <mod name> ──" and indented one level.
/// Cache: global.ntl_modmenu_rows_cache = [signature, row array]; cleared on key confirm / panel open / language switch
/// (row contents change with switch state, so do not let the cache lie).
var _view = variable_global_exists("ntl_modmenu_view") ? string(global.ntl_modmenu_view) : "main";
var _k = ntl_menu_count();
var _modsArr = variable_global_exists("ntl_modmenu_mods") ? global.ntl_modmenu_mods : [];
var _chN = variable_global_exists("ntl_ch") ? array_length(global.ntl_ch) : 0;
var _sig = _view + "|" + string(_k) + "|" + string(_chN) + "|" + string(ntl_modmenu_loaded_count()) + "|"
         + string(ntl_modmenu_modcount()) + "|" + string(global.ntl_lang) + "|" + string(array_length(_modsArr));
if (variable_global_exists("ntl_modmenu_rows_cache") && !is_undefined(global.ntl_modmenu_rows_cache))
{
    var _cc = global.ntl_modmenu_rows_cache;
    if (is_array(_cc) && array_length(_cc) >= 2 && string(_cc[0]) == _sig) return _cc[1];
}

var _rows = [];

if (_view == "main")
{
    array_push(_rows, [ntl_t("menu.chapters"), ntl_ts("menu.ch_count", [string(_chN)]), ntl_t("menu.d_chapters"), 0, 0, "chapters"]);

    // ★ Show "N actually loaded in this build / M installed on disk": showing only a 12 would make people think it is the installed count (a long-standing user request)
    var _ld = ntl_modmenu_loaded_count();
    var _ins = ntl_modmenu_modcount();
    var _vl = (_ld >= 0) ? (string(_ld) + " / " + string(_ins)) : string(_ins);
    array_push(_rows, [ntl_t("menu.mods_loaded"), _vl, ntl_ts("menu.d_loaded", [string(_ld >= 0 ? _ld : 0), string(_ins)]), 0, 0, "mods"]);

    array_push(_rows, [ntl_t("menu.lang"), "< " + string(global.ntl_lang) + " >", ntl_t("menu.d_lang"), 0, 0, "lang"]);
    array_push(_rows, [ntl_t("menu.deploy"), "", ntl_t("menu.d_deploy"), 0, 0, "deploy"]);

    if (_k > 0)
    {
        // Group by owner (keeping registration order; empty owner = generic group). No ds_map, to avoid building and destroying resources every frame.
        var _onames = [];
        var _oidxs = [];
        for (var _i = 0; _i < _k; _i += 1)
        {
            var _m = ntl_menu_entry(_i);
            if (_m == -1) continue;
            var _ow = ds_map_exists(_m, "owner") ? string(ds_map_find_value(_m, "owner")) : "";
            if (string_length(_ow) <= 0) _ow = ntl_t("menu.group_generic");
            var _gi = -1;
            for (var _g = 0; _g < array_length(_onames); _g += 1)
            {
                if (string(_onames[_g]) == _ow) { _gi = _g; break; }
            }
            if (_gi < 0)
            {
                array_push(_onames, _ow);
                array_push(_oidxs, []);
                _gi = array_length(_onames) - 1;
            }
            var _l = _oidxs[_gi];
            array_push(_l, _i);
            _oidxs[_gi] = _l;
        }
        for (var _g2 = 0; _g2 < array_length(_onames); _g2 += 1)
        {
            array_push(_rows, [ntl_ts("menu.group_head", [string(_onames[_g2])]), "", ntl_t("menu.d_group"), 0, 1, ""]);
            var _idx = _oidxs[_g2];
            for (var _j = 0; _j < array_length(_idx); _j += 1)
            {
                var _mm = ntl_menu_entry(real(_idx[_j]));
                if (_mm == -1) continue;
                var _dsc = ds_map_exists(_mm, "desc") ? ntl_menu_text(ds_map_find_value(_mm, "desc")) : "";
                var _act = ds_map_exists(_mm, "action") ? string(ds_map_find_value(_mm, "action")) : "";
                array_push(_rows, [ntl_menu_text(ds_map_find_value(_mm, "label")),
                                   ntl_menu_text(ds_map_find_value(_mm, "value")),
                                   _dsc, 0, 2,
                                   (string_length(_act) > 0) ? ("script:" + _act) : ""]);
            }
        }
    }
    array_push(_rows, [ntl_t("menu.close"), "", ntl_t("menu.d_close"), 0, 0, "close"]);
}
else if (_view == "langs")
{
    var _codes = ntl_lang_list();
    var _cur = string_lower(string(global.ntl_lang));
    for (var _i = 0; _i < array_length(_codes); _i += 1)
    {
        var _code = string_lower(string(_codes[_i]));
        array_push(_rows, [ntl_lang_name(_code), (_code == _cur) ? ntl_t("menu.lang_now_tag") : "", ntl_t("menu.d_lang"), 0, 0, "langset"]);
    }
}
else if (_view == "chapters")
{
    var _n2 = variable_global_exists("ntl_ch") ? array_length(global.ntl_ch) : 0;
    for (var _i = 0; _i < _n2; _i += 1)
    {
        var _cm = global.ntl_ch[_i];
        var _order = real(ds_map_find_value(_cm, "order"));
        var _name = string(ds_map_find_value(_cm, "name"));
        var _kindv = string(ds_map_find_value(_cm, "kind"));
        var _en = ds_map_find_value(_cm, "enabled");
        var _value = "";
        if (_kindv == "official") _value = ntl_t("menu.k_official");
        else if (_kindv == "patch") _value = ntl_t("menu.k_patch");
        else if (_kindv == "timeline") _value = ntl_t("menu.k_timeline");
        else if (_kindv == "external") _value = ntl_t("menu.k_external");
        var _dim = 0;
        if (_en != 1) { _value = ntl_t("root.no_content"); _dim = 1; }
        array_push(_rows, [ntl_ts("menu.ch_line", [string(_order), _name]), _value, ntl_t("menu.d_chapters"), _dim, 0, "goto"]);
    }
}
else
{
    // mods view: directory names under mods/ + "did this build load this mod" + display name/version (read-only, no action)
    for (var _i = 0; _i < array_length(_modsArr); _i += 1)
    {
        var _dn = string(_modsArr[_i]);
        var _info = ntl_modmenu_modinfo(_dn);
        var _on = (real(_info[0]) == 1);
        array_push(_rows, [_dn,
                           _on ? ntl_t("menu.m_loaded") : ntl_t("menu.m_unloaded"),
                           _on ? ntl_ts("menu.d_mods_loaded", [string(_info[1]), string(_info[2])]) : ntl_t("menu.mods_ro"),
                           0, 0, ""]);
    }
}

global.ntl_modmenu_rows_cache = [_sig, _rows];
return _rows;
