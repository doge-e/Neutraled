/// ntl_hook_init() -- initialize the hook system (reads from hook-registry.json)
///
/// ★ Defect 1 fix (1/2): this used to be an **unconditional** global.ntl_hooks = ds_map_create().
///   But global.ntl_hooks is a shared table for "function hooks + event subscriptions": the mod entry script at
///   scr_ntl_init.gml:91 ntl_run_mods() had already subscribed to events with ntl_hook(),
///   while this function runs only at scr_ntl_init.gml:104 -- so the mod's subscriptions were wiped wholesale
///   (on hardware: ntl_hook() returned 0 yet never ran once + the log said "registered 0 hooks (covering 0 scripts)").
///   Now it is an idempotent init; the registry's own slots are reset precisely by key below.
///
///   Idempotence contract: repeated calls reset only "the keys the previous registry write touched" (global.ntl_hook_reg_keys),
///   the mod's own event subscription slots are not among them -- entry scripts can subscribe directly without waiting for this function.
if (!variable_global_exists("ntl_hooks")) global.ntl_hooks = ds_map_create();      // key -> ds_list (function hooks: pre/post/override; event subscriptions: handler list)
if (!variable_global_exists("ntl_bh_map")) global.ntl_bh_map = ds_map_create();    // built-in function name -> ds_list (built-in function hook)
// keys taken by the last registry load: reset only these, never touch the mod's event subscription slots
if (!variable_global_exists("ntl_hook_reg_keys")) global.ntl_hook_reg_keys = ds_list_create();
if (!is_real(global.ntl_hook_reg_keys) || !ds_exists(global.ntl_hook_reg_keys, ds_type_list)) global.ntl_hook_reg_keys = ds_list_create();

var _path = program_directory + "Neutraled/hook-registry.json";
if (!file_exists(_path))
{
    ntl_log("hook", "No hook registry (skipped)");
    return 0;
}

var _txt = "";
var _f = file_text_open_read(_path);
while (!file_text_eof(_f))
{
    _txt += file_text_read_string(_f);
    file_text_readln(_f);
    if (!file_text_eof(_f)) _txt += chr(10);
}
file_text_close(_f);

var _j = undefined;
try { _j = json_parse(_txt); } catch (e) { ntl_log("hook", "[Error] Registry parse failed"); return 0; }
if (_j == undefined) return 0;

var _items = variable_struct_get(_j, "hooks");
if (_items == undefined || !is_array(_items)) return 0;

// ★ Defect 1 fix (2/2): reset only the slots the registry wrote last time (idempotent: repeated init appends no duplicates).
//   These keys are recorded in global.ntl_hook_reg_keys; the mod's event subscription slots are not among them, so they are unaffected.
var _regOld = ds_list_size(global.ntl_hook_reg_keys);
for (var _ro = 0; _ro < _regOld; _ro += 1)
{
    var _rk = ds_list_find_value(global.ntl_hook_reg_keys, _ro);
    if (!ds_map_exists(global.ntl_hooks, _rk)) continue;
    var _rl = ds_map_find_value(global.ntl_hooks, _rk);
    if (is_real(_rl) && ds_exists(_rl, ds_type_list)) ds_list_destroy(_rl);
    ds_map_delete(global.ntl_hooks, _rk);
}
ds_list_clear(global.ntl_hook_reg_keys);

var _n = array_length(_items);
var _cnt = 0;
for (var _i = 0; _i < _n; _i += 1)
{
    var _it = _items[_i];
    if (!is_struct(_it)) continue;
    var _script = string(variable_struct_get(_it, "script"));
    var _mode = string(variable_struct_get(_it, "mode"));
    var _handler = string(variable_struct_get(_it, "handler"));
    var _mod = string(variable_struct_get(_it, "mod"));
    var _source = string(variable_struct_get(_it, "source"));   // lua / ntl

    if (!ds_map_exists(global.ntl_hooks, _script))
        ds_map_add(global.ntl_hooks, _script, ds_list_create());
    var _list = ds_map_find_value(global.ntl_hooks, _script);

    var _h = ds_map_create();
    ds_map_add(_h, "mode", _mode);
    ds_map_add(_h, "handler", _handler);
    ds_map_add(_h, "mod", _mod);
    ds_map_add(_h, "source", _source);
    // moddir: directory of the mod the hook script belongs to (used when building the handler)
    var _md = "";
    try { _md = string(variable_struct_get(_it, "moddir")); } catch (e) { _md = ""; }
    ds_map_add(_h, "moddir", _md);
    ds_list_add(_list, _h);
    ds_list_add(global.ntl_hook_reg_keys, _script);
    _cnt += 1;
}

// ---- built-in function hook (builtin_hooks) ----
var _bhItems = variable_struct_get(_j, "builtin_hooks");
var _bhCnt = 0;
if (_bhItems != undefined && is_array(_bhItems))
{
    var _bn = array_length(_bhItems);
    for (var _bi = 0; _bi < _bn; _bi += 1)
    {
        var _bit = _bhItems[_bi];
        if (!is_struct(_bit)) continue;
        var _bfn = string(variable_struct_get(_bit, "func"));
        // Idempotent: repeated init replaces that function's built-in hook slot (instead of appending duplicates)
        if (ds_map_exists(global.ntl_bh_map, _bfn)) ds_map_delete(global.ntl_bh_map, _bfn);
        ds_map_add(global.ntl_bh_map, _bfn, []);
        var _blist = ds_map_find_value(global.ntl_bh_map, _bfn);
        var _brec = ds_map_create();
        ds_map_add(_brec, "mode", string(variable_struct_get(_bit, "mode")));
        ds_map_add(_brec, "handler", string(variable_struct_get(_bit, "handler")));
        ds_map_add(_brec, "moddir", string(variable_struct_get(_bit, "moddir")));
        ds_map_add(_brec, "script", _bfn);
        array_push(_blist, _brec);
        _bhCnt += 1;
    }
}

// ---- object event hook ----
var _oevCnt = 0;
try { _oevCnt = ntl_oev_init(); } catch (e) { ntl_log("hook", "[ntl] ntl_hook_init.gml:109 ntl_oev_init failed: " + string(e)); }

// The covered count only counts the registry's own script slots (same semantics as before the fix); event subscription slots get their own line --
// they are created by the mod entry script's ntl_hook(), used to be wiped by this function before the fix, and this line is the evidence that they were not wiped.
var _regN = 0;
var _allKeys = ntl_dsmap_keys(global.ntl_hooks);
for (var _kk = 0; _kk < array_length(_allKeys); _kk += 1)
    if (ds_list_find_index(global.ntl_hook_reg_keys, _allKeys[_kk]) >= 0) _regN += 1;
var _evN = array_length(_allKeys) - _regN;

ntl_log("hook", "Registered " + string(_cnt) + " hooks (covering " + string(_regN) + " scripts)");
if (_evN > 0) ntl_log("hook", "Event subscription slots: " + string(_evN) + " (from ntl_hook() in mod entry scripts; not cleared by init)");
if (_bhCnt > 0) ntl_log("hook", "Built-in function hooks: " + string(_bhCnt) + " (" + string(ds_map_size(global.ntl_bh_map)) + " functions)");
return _cnt;
