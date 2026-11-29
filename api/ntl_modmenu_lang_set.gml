/// ntl_modmenu_lang_set(code) -- switch the UI language to the given code (used by the language list / left-right quick switch)
var _code = string_lower(string(argument[0]));
var _list = ntl_lang_list();
var _ok = false;
for (var _i = 0; _i < array_length(_list); _i += 1)
{
    if (string_lower(string(_list[_i])) == _code) _ok = true;
}
if (!_ok) return 0;
if (ntl_lang_set(_code) == 1)
{
    ntl_config_set_lang(_code);
    global.ntl_modmenu_msg = ntl_ts("menu.lang_now", [_code]);
    global.ntl_modmenu_msg_frames = 120;
    ntl_log("modmenu", "[Panel] Language switched to " + _code + " (" + string(array_length(_list)) + " available)");
    return 1;
}
global.ntl_modmenu_msg = ntl_ts("root.lang.fail", [_code]);
global.ntl_modmenu_msg_frames = 120;
ntl_log("modmenu", "[Panel] Language " + _code + " failed to load");
return 0;