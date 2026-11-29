/// ntl_config_load() -- read Neutraled/config.json into global.ntl_cfg
/// Config entries (all optional):
///   auto_skip_selector : auto-skip the chapter selector and go straight into auto_chapter
///   auto_chapter       : chapter number to enter automatically (1-7 official; use auto_chapter_id for mod chapters)
///   auto_chapter_id    : specify the chapter id directly (e.g. timeline:4:mod:alt)
///   auto_skip_delay    : frames to wait before skipping (default 90)
///   auto_skip_intro    : try to skip the opening scene inside a chapter (experimental)
///   debug_live         : enable live script debug logging
///   skip_legend / skip_logo / intro_delay / lang
///   ★ C4 P1-8 canonical keys: auto_skip / skip_intro (the old keys auto_skip_selector / auto_skip_intro / skip_legend /
///     skip_logo are still read; below the canonical keys are expanded into the old keys, so old read sites work without changes)
/// ★ 2026-09-27: for candidate paths see ntl_config_paths() (save area + game root; root builds are shadowed by the GM file sandbox).
///   Rule: **read both**, the one read later (the game root copy) overrides the one read first (the save area copy); after reading, mirror the game root copy's text
///   back to the save area -> language changes made in-chapter / config changes made via the CLI reach the chapter selector on the next launch.

global.ntl_cfg = ds_map_create();
ds_map_add(global.ntl_cfg, "auto_skip_selector", 0);
ds_map_add(global.ntl_cfg, "auto_chapter", 0);
ds_map_add(global.ntl_cfg, "auto_chapter_id", "");
ds_map_add(global.ntl_cfg, "auto_skip_delay", 90);
ds_map_add(global.ntl_cfg, "auto_skip_intro", 0);
ds_map_add(global.ntl_cfg, "skip_legend", 0);      // Skip the "legend" screen
ds_map_add(global.ntl_cfg, "skip_logo", 0);        // Skip the "DELTARUNE" title card
ds_map_add(global.ntl_cfg, "intro_delay", 45);     // Frames to wait before skipping
ds_map_add(global.ntl_cfg, "debug_live", 0);
ds_map_add(global.ntl_cfg, "lang", "auto");     // zh / en / auto -- only affects UI text added by Neutraled
ds_map_add(global.ntl_cfg, "audio_sniff", 0);   // ★ Audio diagnostics switch (off by default; see api/ntl_audio_report.gml)
// ★ C4 P1-8 canonical keys (single source of truth; the old keys are only expanded views of them)
ds_map_add(global.ntl_cfg, "auto_skip", 0);      // = old auto_skip_selector
ds_map_add(global.ntl_cfg, "skip_intro", 0);     // = old auto_skip_intro / skip_legend / skip_logo
ds_map_add(global.ntl_cfg, "schema_version", 2); // Config file schema version (written by builder --config-migrate)

var _paths = ntl_config_paths();
var _pList = "";
for (var _pj = 0; _pj < array_length(_paths); _pj += 1)
{
    if (_pj > 0) _pList += " | ";
    _pList += string(_paths[_pj]);
}
var _js = [];        // Parsed structs (one-to-one with _srcs)
var _srcs = [];      // Corresponding paths
for (var _pi = 0; _pi < array_length(_paths); _pi += 1)
{
    var _p = _paths[_pi];
    var _t = ntl_config_read_text(_p);
    if (_t == "") continue;
    var _one = undefined;
    try { _one = json_parse(_t); }
    catch (e)
    {
        // Fallback: retry after stripping comment fields (some editors write escapes or comments)
        ntl_log("cfg", "[Warning] First parse of config.json failed, trying tolerant parse: " + _p);
        var _clean = "";
        var _len = string_length(_t);
        var _i = 1;
        while (_i <= _len)
        {
            var _c = string_char_at(_t, _i);
            if (_c == chr(9) || _c == chr(10) || _c == chr(13)) { _i += 1; continue; }
            _clean += _c;
            _i += 1;
        }
        try { _one = json_parse(_clean); } catch (e2) { _one = undefined; }
    }
    if (_one == undefined)
    {
        ntl_log("cfg", "[Error] config.json cannot be parsed, skipping this one: " + _p);
        continue;
    }
    array_push(_js, _one);
    array_push(_srcs, _p);
}
var _n = array_length(_js);
if (_n == 0)
{
    ntl_log("cfg", "No usable config.json found (using default config), candidate paths: " + _pList);
    return 0;
}

// Always use variable_struct_get (the struct.field form is unreliable under UTMT compilation)
// Note: no inner function definitions here (unreliable across scopes), everything is inlined
// ★ 2026-10-03: generic keys pass straight through -- the whitelist only covers the known entries that "need type normalization"; all other keys (such as audio_sniff,
//   theme, base_mod) go into global.ntl_cfg as-is here, so new switches no longer require touching the loader.
//   Order: pass-through first, whitelist normalization afterwards (booleans/numbers are normalized to 0/1 and real below).
for (var _gi = 0; _gi < _n; _gi += 1)
{
    var _gj = _js[_gi];
    var _gkeys = variable_struct_get_names(_gj);
    for (var _gk = 0; _gk < array_length(_gkeys); _gk += 1)
    {
        var _gname = _gkeys[_gk];
        var _gval = variable_struct_get(_gj, _gname);
        if (_gval == undefined) continue;
        ds_map_replace(global.ntl_cfg, _gname, _gval);
    }
}

var _keys = [
    ["auto_skip_selector", 1], ["auto_skip_intro", 1], ["debug_live", 1], ["audio_sniff", 1],
    ["skip_legend", 1], ["skip_logo", 1], ["auto_skip", 1], ["skip_intro", 1],
    ["auto_chapter", 0], ["auto_skip_delay", 0], ["intro_delay", 0], ["schema_version", 0],
    ["auto_chapter_id", 2], ["lang", 2]
];
// Record whether the canonical key actually appears in the file (default values do not count); expand it into the old keys only if it is written in the file,
// otherwise a config that "only wrote the old key" would be wrongly treated as off by default.
var _sawAutoSkip = 0;
var _sawSkipIntro = 0;
for (var _si = 0; _si < _n; _si += 1)
{
    // The later copy (game root) overrides the earlier one (save area)
    var _j = _js[_si];
    var _diag = "";
    var _kc = array_length(_keys);
    for (var _ki = 0; _ki < _kc; _ki += 1)
    {
        var _key = _keys[_ki][0];
        var _kind = _keys[_ki][1];
        var _v = variable_struct_get(_j, _key);
        if (_v == undefined) continue;
        if (_key == "auto_skip") _sawAutoSkip = 1;
        if (_key == "skip_intro") _sawSkipIntro = 1;

        if (_kind == 1)
        {
            var _b = (_v == true || _v == 1) ? 1 : 0;
            ds_map_replace(global.ntl_cfg, _key, _b);
            _diag += _key + "=" + string(_b) + " ";
        }
        else if (_kind == 0)
        {
            var _rn = real(_v);
            ds_map_replace(global.ntl_cfg, _key, _rn);
            _diag += _key + "=" + string(_rn) + " ";
        }
        else
        {
            var _s = string(_v);
            if (string_length(_s) > 0) ds_map_replace(global.ntl_cfg, _key, _s);
            _diag += _key + "=" + _s + " ";
        }
    }
    ntl_log("cfg", "Parsing field [" + string(_si + 1) + "/" + string(_n) + " " + string(_srcs[_si]) + "]: " + _diag);
}

// ★ C4 P1-8: one-way expansion from canonical keys -> old keys (the old read sites ntl_autoskip / ntl_skip_intro / Step_1 need no changes).
//   Expand only when the canonical key is written in the file; whatever the old keys write still takes effect and does not override the canonical keys in reverse.
if (_sawAutoSkip == 1)
{
    var _rvAuto = ds_map_find_value(global.ntl_cfg, "auto_skip");
    var _bAuto = (_rvAuto == 1 || _rvAuto == true) ? 1 : 0;
    ds_map_replace(global.ntl_cfg, "auto_skip_selector", _bAuto);
    ntl_log("cfg", "[Config] auto_skip=" + string(_bAuto) + " → expanded to legacy key auto_skip_selector");
}
if (_sawSkipIntro == 1)
{
    var _rvIntro = ds_map_find_value(global.ntl_cfg, "skip_intro");
    var _bIntro = (_rvIntro == 1 || _rvIntro == true) ? 1 : 0;
    ds_map_replace(global.ntl_cfg, "auto_skip_intro", _bIntro);
    ds_map_replace(global.ntl_cfg, "skip_legend", _bIntro);
    ds_map_replace(global.ntl_cfg, "skip_logo", _bIntro);
    ntl_log("cfg", "[Config] skip_intro=" + string(_bIntro) + " → expanded to legacy keys auto_skip_intro/skip_legend/skip_logo");
}

// Mirror: make the two copies converge (save area missing/different -> overwrite with the game root copy; game root missing -> write the save area copy into it)
var _save = _paths[0];
var _bundle = _paths[array_length(_paths) - 1];
if (_save != _bundle)
{
    var _bTxt = ntl_config_read_text(_bundle);
    var _sTxt = ntl_config_read_text(_save);
    if (_bTxt == "" && _sTxt != "")
    {
        if (ntl_config_write_text(_bundle, _sTxt)) ntl_log("cfg", "Back-filled the save-area config.json into the game root: " + _bundle);
    }
    else if (_bTxt != "" && _bTxt != _sTxt)
    {
        if (ntl_config_write_text(_save, _bTxt)) ntl_log("cfg", "Mirrored the game-root config.json into the save area: " + _save);
    }
}
var _srcList = "";
for (var _li = 0; _li < array_length(_srcs); _li += 1)
{
    if (_li > 0) _srcList += " | ";
    _srcList += string(_srcs[_li]);
}
ntl_log("cfg", "Config source: " + _srcList + "  game_save_id=" + string(game_save_id) + "  working_dir=" + string(working_directory));
return 1;
