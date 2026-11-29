/// ntl_menu_text(s) -- panel text resolution: "i18n:key name" goes through the i18n table, anything else is returned as is
var _s = string(argument[0]);
if (string_length(_s) > 5 && string_copy(_s, 1, 5) == "i18n:") return ntl_t(string_delete(_s, 1, 5));
return _s;