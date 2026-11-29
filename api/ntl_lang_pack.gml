/// ntl_lang_pack(code) - load an **external language pack** (Neutraled/lang/lang_<code>.json), supporting any language.
///
/// File format (shares the same spec as LangPacks on the builder side):
///   { "code": "ja", "name": "Japanese", "map": { "Chinese source": "translation", ... } }
///
/// Semantics:
///   1) A language pack's keys are the **Chinese source text** (the L() argument on the builder side, the Chinese-side value in the GML tables);
///   2) This function merges the zh table (symbol key → Chinese) with the pack's map (Chinese → translation) into one new table (symbol key → translation),
///      registered into global.ntl_i18n[code] - so ntl_t / ntl_ts / ntl_tf speak any language without a single line changing;
///   3) entries that cannot be found **fall back to Chinese** (better to show Chinese than leave a blank);
///   4) zh / en do not go through here (they are hard-coded tables and more accurate).
///
/// Returns: 1 = loaded and registered (idempotent: repeated calls for the same language return 1 immediately); 0 = missing file / parse failure (the caller keeps the original language).
var _code = string_lower(string_trim(string(argument[0])));
if (_code == "" || _code == "zh" || _code == "en") return 0;
if (!variable_global_exists("ntl_i18n")) return 0;
var _L = global.ntl_i18n;
if (ds_map_exists(_L, _code)) return 1;                 // Idempotent: already registered

var _zh = undefined;
try { _zh = ds_map_find_value(_L, "zh"); } catch (e0) { _zh = undefined; }
if (is_undefined(_zh) || !is_real(_zh) || !ds_exists(_zh, ds_type_map)) return 0;

/// Path: program_directory is always the game root (see the comment in ntl_product_scope.gml: all products share one exe),
/// but external-engine / Kristal-merged products may start with a different cwd, so also fall back to working_directory.
var _rel = "Neutraled/lang/lang_" + _code + ".json";
var _txt = "";
var _cands = [ program_directory + _rel, string(working_directory) + _rel ];
for (var _i = 0; _i < array_length(_cands); _i++)
{
    if (file_exists(_cands[_i])) { _txt = ntl_live_file_read(_cands[_i]); break; }
}
if (_txt == "")
{
    ntl_log("i18n", "Language pack missing, keeping the current language: " + _rel);
    return 0;
}

var _j = undefined;
try { _j = json_parse(_txt); } catch (e1) { _j = undefined; }
if (_j == undefined) { ntl_log("i18n", "[Error] Language pack parse failed: " + _rel); return 0; }

var _map = undefined;
try { _map = variable_struct_get(_j, "map"); } catch (e2) { _map = undefined; }
if (_map == undefined) { ntl_log("i18n", "[Error] Language pack is missing the map field: " + _rel); return 0; }

/// Build the new table by **walking the keys of the zh table** (key set stays identical to zh; missing translations stay Chinese).
var _tbl = ds_map_create();
var _ks = ntl_dsmap_keys(_zh);
var _nk = array_length(_ks);
var _hit = 0;
for (var _k = 0; _k < _nk; _k++)
{
    var _key = _ks[_k];
    var _srcs = string(ds_map_find_value(_zh, _key));
    var _dst = _srcs;
    var _has = false;
    try { _has = variable_struct_exists(_map, _srcs); } catch (e3) { _has = false; }
    if (_has)
    {
        var _v = "";
        try { _v = string(variable_struct_get(_map, _srcs)); } catch (e4) { _v = ""; }
        /// Drop empty translations and placeholders where "translation == Chinese" - this guarantees a Chinese fallback instead of blanks or duplicated source text
        if (_v != "" && _v != _srcs) { _dst = _v; _hit += 1; }
    }
    ds_map_add(_tbl, _key, _dst);
}
ds_map_add(_L, _code, _tbl);
ntl_log("i18n", "Language pack loaded: " + _code + " (" + string(_hit) + "/" + string(_nk) + " translation hits)");
return 1;
