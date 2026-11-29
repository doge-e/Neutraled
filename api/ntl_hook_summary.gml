/// ntl_hook_summary() -- print a hook conflict summary (which functions were changed by multiple mods)
if (!variable_global_exists("ntl_hooks")) { ntl_console_log(ntl_t("hook.none")); return 0; }
var _keys = ntl_dsmap_keys(global.ntl_hooks);
var _conflict = 0;
var _total = 0;
for (var _i = 0; _i < array_length(_keys); _i += 1)
{
    var _l = ds_map_find_value(global.ntl_hooks, _keys[_i]);
    var _n = ds_list_size(_l);
    _total += _n;
    if (_n > 1)
    {
        _conflict += 1;
        var _mods = "";
        for (var _j = 0; _j < _n; _j += 1)
        {
            var _h = ds_list_find_value(_l, _j);
            if (_j > 0) _mods += " + ";
            // ★ Elements of function hook slots are ds_map (api/ntl_hook_init.gml:68 uses ds_map_create);
            //   elements of event subscription slots are script indices (real) -> only ds_map is accepted here, otherwise a script index would be used as a map
            if (!is_real(_h) || !ds_exists(_h, ds_type_map) || !ds_map_exists(_h, "mode")) { _mods += ntl_t("hook.evsub"); continue; }
            _mods += string(ds_map_find_value(_h, "mod")) + "(" + string(ds_map_find_value(_h, "mode")) + ")";
        }
        ntl_console_log(ntl_ts("hook.multi", [_keys[_i], _mods]));
    }
}
ntl_console_log(ntl_ts("hook.sum", [_total, _conflict]));
if (_conflict > 0) ntl_console_log(ntl_t("hook.chain"));
return _conflict;
