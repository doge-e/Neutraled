/// ntl_console_vars(prefix) -- list the current values of global variables (for debugging)
var _pre = string_lower(string(argument[0]));

// GM has no API to "enumerate all globals", so we enumerate the namespaces we care about
// ★ Fix: the old list had "ntl_ready" twice (one duplicate line), and the common entries for console/pause/language etc. were added
var _names = [
    "ntl_version", "ntl_live_api", "ntl_lang", "ntl_frames", "ntl_ready",
    "ntl_console_open", "ntl_console_input", "ntl_console_lines_shown", "ntl_console_alpha",
    "ntl_console_filter_mode", "ntl_paused", "ntl_step_frames", "ntl_god",
    "ntl_lua_err", "ntl_ctx_module", "ntl_ctx_event",
    "ntl_obj_count", "ntl_near_count", "ntl_interact_count", "ntl_interact_name",
    "ntl_ch_sel", "ntl_ch_page", "ntl_ch_search", "ntl_ch_search_mode",
    "ntl_say_text"
];

ntl_console_log(ntl_t("vars.head"));
var _shown = 0;
for (var _i = 0; _i < array_length(_names); _i += 1)
{
    var _nm = _names[_i];
    if (_pre != "" && string_pos(_pre, string_lower(_nm)) <= 0) continue;
    if (!variable_global_exists(_nm)) continue;
    var _v = variable_global_get(_nm);
    var _sv = "";
    if (_v == undefined) _sv = "nil";
    else if (is_real(_v)) _sv = string(_v);
    else if (is_bool(_v)) _sv = (_v ? "true" : "false");
    else if (is_string(_v)) _sv = "\"" + string_copy(_v, 1, 60) + "\"";
    else _sv = "<" + string(typeof(_v)) + ">";
    ntl_console_log("  " + _nm + " = " + _sv);
    _shown += 1;
}
if (_shown == 0) ntl_console_log(ntl_t("vars.none"));
// ★ Anti-footgun fix: it used to list only 19 names and gave no clue about "how to query more"
ntl_console_log(ntl_ts("vars.count", [string(_shown), string(array_length(_names))]));
if (_pre == "") ntl_console_log(ntl_t("vars.tip"));
return 0;
