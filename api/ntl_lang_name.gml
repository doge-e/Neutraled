/// ntl_lang_name(code) -- the language's native name (for the panel's language list; unrecognized falls back to the uppercased code)
var _c = string_lower(string(argument[0]));
switch (_c)
{
    case "zh": return "中文";
    case "en": return "English";
    case "ja": return "日本語";
    case "de": return "Deutsch";
    case "es": return "Español";
    case "fr": return "Français";
    case "pt": return "Português";
    case "ru": return "Русский";
    case "ko": return "한국어";
    case "it": return "Italiano";
}
return string_upper(_c);