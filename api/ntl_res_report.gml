/// ntl_res_report() -- resource usage report (leak detection)
/// ★ F5 wiring: the report is triggered by the user typing res -> everything uses force=1 and is not affected by the filter
if (!variable_global_exists("ntl_res_tracked"))
{
    ntl_console_log(ntl_t("res.off"), 1);
    return 0;
}
var _kinds = ntl_dsmap_keys(global.ntl_res_tracked);
var _total = 0;
for (var _i = 0; _i < array_length(_kinds); _i += 1)
{
    var _k = string(_kinds[_i]);
    var _m = ds_map_find_value(global.ntl_res_tracked, _k);
    if (!is_real(_m) || !ds_exists(_m, ds_type_map)) continue;
    var _n = ds_map_size(_m);
    _total += _n;
    ntl_console_log(ntl_ts("res.line", [_k, _n]), 1);
    if (_n > 200) ntl_console_log(ntl_t("res.many"), 1);
}
if (_total == 0) ntl_console_log(ntl_t("res.none"), 1);
return _total;
