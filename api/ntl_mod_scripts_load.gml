/// ntl_mod_scripts_load() - load every mod's own Lua scripts under mods/
/// ★ This step is the prerequisite for **mod interop**: without it, a mod's main.lua never runs at all.
///
/// Fix history:
///   1) Chapter detection used to count digits in a while loop, which yielded "chapter4_" (an extra underscore) → now it uses the configured chapter number directly
///   2) Directory enumeration used to rely on file_find_first alone → now it has a multi-level fallback chain
///   3) Leaf directories used to load as [_chap, "root"] (treating root as a wildcard) → a chapter process would load root-scope
///      mod scripts, but the live bridge of the root leaf is compiled only into the root product → `[error] unknown function: <slug>_hooks`.
///      Now it loads only the current target [_chap]: root is a target name, not "applies to all chapters" (see the comment at :66 below).
///   4) The scope source used to be guessed from the path alone (impossible for timeline products → fell back to config.auto_chapter, which never follows the product
///      update) → now it reads Neutraled/scope.json (ntl_product_scope), written into this product at deploy time, first,
///      with the path and config only as a last resort.
///   5) Only `mods/<mod>/<author>/<chapter>/mod.json` (format B) was recognized → format A
///      `mods/<chapter>/<mod>/` and the Lua of format C `mods/<mod>/mod.json` never ran
///      (the builder's ModScanner.cs:47-84 recognizes all three formats, while the run time used to recognize only B).
///      Now all three formats are collected into candidate leaves; for C the chapter comes from mod.json's chapter (absent = applies to all chapters,
///      matching the effChapter semantics of builder/Mods.cs:357-359).
var _root = program_directory + "Neutraled/mods/";
ntl_log("live", "[mod scripts] Scanning root: " + _root);

if (!directory_exists(_root))
{
    ntl_log("live", "[mod scripts] Directory does not exist, skipped");
    return 0;
}
if (!variable_global_exists("ntl_live_mods")) global.ntl_live_mods = ds_list_create();

// ---- Current scope: **read the product manifest first** (the only source that isn't a guess), then infer from the path, and only then fall back to config ----
//   ⚠ The old code guessed only from digits in working_directory: the directory name of a timeline product
//     ntl_timeline_9_ntl_chapter_c3a8e36c4_c3a8e36c4 has an underscore after "chapter" → nothing to guess →
//     falls back to config.auto_chapter, but auto_chapter never follows the product ⇒ mod scripts of another product get loaded
//     (the bridge function isn't in this product → [live] [error] unknown function: <slug>_hooks), and with auto_chapter=0 nothing at all is loaded.
//     Verified on 2026-09-26 by audit and real-machine logs.
var _chap = ntl_product_scope();
var _chapFrom = (_chap != "") ? "artifact scope.json" : "";
if (_chap == "")
{
    var _wd = string_lower(string(working_directory));
    var _ci = string_pos("chapter", _wd);
    if (_ci > 0)
    {
        var _p = _ci + 7;
        var _num = "";
        while (_p <= string_length(_wd))
        {
            var _ch = string_copy(_wd, _p, 1);
            if (string_pos(_ch, "0123456789") <= 0) break;
            _num += _ch;
            _p += 1;
        }
        if (_num != "") { _chap = "chapter" + _num; _chapFrom = "inferred from working_directory"; }
    }
}
if (_chap == "")
{
    if (ntl_is_root() == 1) { _chap = "root"; _chapFrom = "ntl_is_root()"; }
    else if (variable_global_exists("ntl_cfg"))
    {
        var _cfgCh = ds_map_find_value(global.ntl_cfg, "auto_chapter");
        if (_cfgCh > 0) { _chap = "chapter" + string(_cfgCh); _chapFrom = "config.auto_chapter (fallback)"; }
    }
}
if (_chapFrom == "") _chapFrom = "none (external chapter / undeployed artifact)";
ntl_log("live", "[mod scripts] Current chapter: " + _chap + " (source: " + _chapFrom + ")");

// ---- Collect candidate leaves (all three directory formats, aligned with builder/ModScanner.cs:47-84) ----
//   A. mods/<chapter>/<mod>/
//   B. mods/<mod>/<author>/<chapter>/
//   C. mods/<mod>/mod.json           (the chapter lives in mod.json; absent = applies to all chapters)
// Leaf name = which product this mod goes into; root is a target name, not a wildcard (see the comment below).
var _candDir = [];
var _candId = [];
var _candChap = [];

var _modNames = ntl_dir_list(_root);
ntl_log("live", "[mod scripts] mods/ has " + string(array_length(_modNames)) + " entries");

for (var _mi = 0; _mi < array_length(_modNames); _mi += 1)
{
    var _nm = _modNames[_mi];
    var _md = _root + _nm + "/";
    if (!directory_exists(_md)) continue;
    var _nlower = string_lower(_nm);
    var _nameIsChapDir = (_nlower == "root") || ((string_pos("chapter", _nlower) == 1) && string_length(_nm) > 7);

    if (_nameIsChapDir)
    {
        // A. Old format: mods/<chapter>/<mod>/ - collect only the current target's leaves.
        if (_nm != _chap) continue;
        var _subs = ntl_dir_list(_md);
        for (var _si = 0; _si < array_length(_subs); _si += 1)
        {
            var _sd = _md + _subs[_si] + "/";
            if (!directory_exists(_sd)) continue;
            array_push(_candDir, _sd);
            array_push(_candId, _subs[_si]);
            array_push(_candChap, _chap);
        }
        continue;
    }

    // B. New format: mods/<mod>/<author>/<chapter>/
    var _authors = ntl_dir_list(_md);
    var _matchedNew = 0;
    for (var _ai = 0; _ai < array_length(_authors); _ai += 1)
    {
        var _ad = _md + _authors[_ai] + "/";
        if (!directory_exists(_ad)) continue;
        var _chaps = ntl_dir_list(_ad);
        for (var _cj = 0; _cj < array_length(_chaps); _cj += 1)
        {
            var _cn = _chaps[_cj];
            var _cl = string_lower(_cn);
            var _isChap = (_cl == "root") || ((string_pos("chapter", _cl) == 1) && string_length(_cn) > 7);
            if (!_isChap) continue;
            _matchedNew = 1;
            // ★ Load only the **current target's** leaf directories (exact match, same as the builder).
            //   `root` is a **target name** (the root / chapter-selector product), **not** a wildcard meaning "applies to all chapters":
            //     - builder/Mods.cs:454-456 IsChapterFolder recognizes only `root` and `chapter*`;
            //     - builder/Mods.cs:357-359 matches exactly on `effChapter == chapter` to decide which product to deploy to.
            //   So the gml under `mods/<mod>/<author>/root/` (including the live bridge <slug>_hooks) exists only in the root product.
            //   This used to be [_chap, "root"] here → a chapter process would also load root-scope mod scripts,
            //   the bridge function doesn't exist in chapter products → `[live] [error] unknown function: <slug>_hooks` (reproduced on a real machine 2026-09-26).
            if (_cn != _chap) continue;
            array_push(_candDir, _ad + _cn + "/");
            array_push(_candId, _nm);
            array_push(_candChap, _cn);
        }
    }
    if (_matchedNew == 1) continue;

    // C. Old format (no leaf layer): mods/<mod>/mod.json - the chapter is read from the manifest later.
    if (file_exists(_md + "mod.json"))
    {
        array_push(_candDir, _md);
        array_push(_candId, _nm);
        array_push(_candChap, "");
    }
}

// ---- Load each candidate leaf (duplicate guard / BOM stripping / enabled / scripts table) ----
var _added = 0;
var _dupSkipped = 0;
var _names = [];

for (var _li = 0; _li < array_length(_candDir); _li += 1)
{
    var _cd = _candDir[_li];
    var _mjPath = _cd + "mod.json";
    if (!file_exists(_mjPath)) continue;

    // Duplicate-load guard: the same mod leaf (same directory) enters the table only once.
    //   Both ntl_live_init() and frame 2 of Step_1 call this function, and hot reload re-runs it too;
    //   without this guard the same mod entered the table twice in a chapter process (on_init ran twice, hooks were registered twice).
    var _dup = 0;
    for (var _di = 0; _di < ds_list_size(global.ntl_live_mods); _di += 1)
    {
        var _de = ds_list_find_value(global.ntl_live_mods, _di);
        if (ds_map_find_value(_de, "dir") == _cd) { _dup = 1; break; }
    }
    if (_dup == 1) { _dupSkipped += 1; continue; }

    var _mj = undefined;
    try { _mj = json_parse(ntl_live_file_read(_mjPath)); } catch (e) { ntl_log("live", "[Error] mod.json parse failed (skipped): " + _mjPath + " → " + string(e)); continue; }
    if (_mj == undefined) continue;

    // The chapter for format C comes from mod.json; absent (empty) = applies to all chapters, matching the builder's effChapter semantics.
    if (_candChap[_li] == "")
    {
        var _mc = "";
        if (variable_struct_exists(_mj, "chapter")) _mc = string(variable_struct_get(_mj, "chapter"));
        if (_mc != "" && _mc != _chap) continue;
    }

    if (!variable_struct_exists(_mj, "scripts")) continue;

    // enabled: false → skip
    if (variable_struct_exists(_mj, "enabled"))
    {
        var _en = variable_struct_get(_mj, "enabled");
        if (_en == false) continue;
    }

    var _entry = ds_map_create();
    var _modId = variable_struct_exists(_mj, "id") ? string(variable_struct_get(_mj, "id")) : _candId[_li];
    ds_map_add(_entry, "name", _modId);
    ds_map_add(_entry, "dir", _cd);
    ds_map_add(_entry, "env", ntl_e_new_env());
    ds_map_add(_entry, "hooks", ds_map_create());
    ds_map_add(_entry, "cache", ds_map_create());
    ds_map_add(_entry, "astcache", ds_map_create());
    ds_map_add(_entry, "from_mods", 1);

    var _scripts = _mj.scripts;
    var _skeys = variable_struct_get_names(_scripts);
    for (var _sk = 0; _sk < array_length(_skeys); _sk += 1)
    {
        var _ev = _skeys[_sk];
        var _file = string(variable_struct_get(_scripts, _ev));
        ds_map_add(ds_map_find_value(_entry, "hooks"), _ev, _file);
    }
    ds_list_add(global.ntl_live_mods, _entry);
    array_push(_names, _modId + "/" + _candChap[_li] + (string_length(_candChap[_li]) == 0 ? "(mod.json chapter)" : ""));
    _added += 1;
}

if (_added > 0)
    ntl_log("live", "[mod scripts] Loaded " + string(_added) + " entries: " + ntl_string_join_ext(", ", _names));
else if (_dupSkipped > 0)
    ntl_log("live", "[mod scripts] " + string(_dupSkipped) + " already loaded (duplicate load skipped to avoid registering hooks twice)");
else
    ntl_log("live", "[mod scripts] No loadable mod scripts found (check mods/<mod>/<author>/" + _chap + "/mod.json or legacy format mods/<" + _chap + ">/<mod>/mod.json)");
return _added;
