// ntl_console_exec(cmdline) -- parse and execute one console command
//
// ★ Scope resolution (user requirement):
//   1) Aliases (those defined by alias) take priority
//   2) Built-in commands (ntl's) -- no prefix needed
//   3) mod commands -- must carry the "modid:cmd" prefix, each in its own namespace
//   4) None of the above -> print "unrecognized command" and suggest eval <expression> (★ no automatic evaluation; eval is the only evaluation entry)
var _line = string_trim(string(argument[0]));
if (string_length(_line) <= 0) return 0;

ntl_console_log("> " + _line);

// Parse the command name and arguments
var _sp = string_pos(" ", _line);
var _cmd = _line;
var _rest = "";
if (_sp > 0)
{
    _cmd = string_copy(_line, 1, _sp - 1);
    _rest = string_trim(string_delete(_line, 1, _sp));
}

// ★ Built-in command names are case-insensitive (user-tested: entering MODS was judged "unrecognized command")
//   Case-fold only command names without ":" -- for mod commands "modid:cmd" the prefix is kept as-is.
if (string_pos(":", _cmd) <= 0) _cmd = string_lower(_cmd);

// ★★ Defensive (lesson measured 2026-09-28): the whole dispatch is wrapped in try/catch.
//   A run time error inside any single command is only printed in the console; it must never take the game process down.
//   (Incident: maps -> internal file_find_next() overran at the end -> uncaught fatal error -> DELTARUNE vanished outright, with no log record at all.)
try
{

// ---------- 1) Alias expansion ----------
if (variable_global_exists("ntl_console_aliases") && ds_map_exists(global.ntl_console_aliases, _cmd))
{
    var _exp = string(ds_map_find_value(global.ntl_console_aliases, _cmd));
    ntl_console_log(ntl_t("out.alias") + _cmd + " → " + _exp);
    var _parts = string_split(_exp, ";");
    for (var _ai = 0; _ai < array_length(_parts); _ai += 1)
    {
        var _one = string_trim(_parts[_ai]);
        if (_one != "") ntl_console_exec(_one);
    }
    return 0;
}

// ---------- 2) Built-in command dispatch ----------

// ===== Informational =====
if (_cmd == "help")      { ntl_console_help(_rest); return 0; }
if (_cmd == "cmds")      { ntl_console_cmds(_rest); return 0; }
if (_cmd == "version")   { ntl_console_log("Neutraled API " + global.ntl_version + "  (live " + global.ntl_live_api + ")"); return 0; }
if (_cmd == "api")       { ntl_console_api(_rest); return 0; }
if (_cmd == "vars")      { ntl_console_vars(_rest); return 0; }
if (_cmd == "profile")   { ntl_console_profile(); return 0; }

// Informational (mods/hooks/modinfo/timing)
if (_cmd == "mods" || _cmd == "hooks" || _cmd == "modinfo" || _cmd == "timing")
{ ntl_console_info(_cmd, _rest); return 0; }

// State
if (_cmd == "room" || _cmd == "inst" || _cmd == "objs" || _cmd == "flags" ||
    _cmd == "player" || _cmd == "maps" || _cmd == "saves" || _cmd == "cache" || _cmd == "world")
{ ntl_console_state(_cmd, _rest); return 0; }

// Actions
if (_cmd == "goto" || _cmd == "loadmap" || _cmd == "spawn" || _cmd == "destroy" ||
    _cmd == "setvar" || _cmd == "setflag" || _cmd == "screenshot")
{ ntl_console_action(_cmd, _rest); return 0; }
// ★ Dry-run switch (rehearsal mode for destructive commands)
if (_cmd == "dry")       { ntl_console_dry(_rest); return 0; }
if (_cmd == "reload")    { ntl_console_log(ntl_t("act.reloading")); try { ntl_live_reload(); } catch (e) { ntl_log("console", "[ntl] ntl_console_exec.gml:60 reload failed: " + string(e)); } return 0; }
if (_cmd == "clear")     { ds_list_clear(global.ntl_console_lines); global.ntl_console_dropped = 0; ntl_console_log(ntl_t("act.cleared")); return 0; }
if (_cmd == "quit")      { global.ntl_console_open = false; return 0; }

// ===== Debug =====
if (_cmd == "eval")      { ntl_console_eval(_rest); return 0; }
// ★ Defect 3 fix: exec and eval both used to go through ntl_console_eval(_rest) (one implementation),
//   while the docs say exec runs Lua code and eval evaluates expressions. Now exec goes through ntl_console_exec_lua(): it really executes a statement block.
if (_cmd == "exec")      { ntl_console_exec_lua(_rest); return 0; }
if (_cmd == "log")       { ntl_console_log(_rest); ntl_log("user", _rest); return 0; }
if (_cmd == "lang")      { ntl_lang_set(_rest); return 0; }
if (_cmd == "filter")    { ntl_console_filter(_rest); return 0; }
// ★ F5 wiring for ntl_res_report / ntl_res_untrack -- resource monitoring
if (_cmd == "res")
{
    var _resArg = string_lower(string_trim(_rest));
    if (_resArg == "" || _resArg == "all")
    {
        ntl_console_log(ntl_t("exec.res_head"), 1);
        ntl_res_report();
        return 0;
    }
    if (string_pos("untrack ", _resArg) == 1)
    {
        var _ub = string_trim(string_delete(_rest, 1, 8));
        var _us = string_pos(" ", _ub);
        if (_us <= 0)
        {
            ntl_console_log(ntl_t("exec.res_untrack_u"), 1);
            return 0;
        }
        var _uk = string_copy(_ub, 1, _us - 1);
        var _uid = string_delete(_ub, 1, _us);
        ntl_console_log("res untrack " + _uk + " " + _uid + " -> " + string(ntl_res_untrack(_uk, real(_uid))), 1);
        return 0;
    }
    ntl_console_log(ntl_t("exec.res_u"), 1);
    return 0;
}
// ★ F5 wiring for ntl_console_help_lookup -- name lookup
if (_cmd == "whatis")
{
    if (string_trim(_rest) == "") ntl_console_log(ntl_t("exec.whatis_u"), 1);
    else ntl_console_help_lookup(string_trim(_rest));
    return 0;
}
if (_cmd == "save")      { ntl_console_save(_rest); return 0; }
if (_cmd == "style")     { ntl_console_style(_rest); return 0; }
if (_cmd == "timeit")    { ntl_console_timed_exec(_rest); return 0; }
if (_cmd == "hist")
{
    // ★ Anti-usability fix: this whole block was hard-coded English ("History cleared" / "Command history (N):" / the Ctrl+Up/Down hint),
    //   unreadable under zh; switched to i18n keys, and clear is persisted too (otherwise the next launch reads it back from the file).
    var _ha = string_lower(string_trim(_rest));
    if (_ha == "clear")
    {
        global.ntl_console_history = [];
        ntl_console_history_save();
        ntl_console_log(ntl_t("hist.cleared"));
        return 0;
    }
    if (_ha == "save")
    {
        var _hp = ntl_console_history_save();
        if (_hp == "") ntl_console_log(ntl_t("hist.empty"));
        else ntl_console_log(ntl_ts("hist.saved", [_hp]));
        return 0;
    }
    var _hh = global.ntl_console_history;
    if (array_length(_hh) == 0) { ntl_console_log(ntl_t("hist.empty")); return 0; }
    var _s2 = max(0, array_length(_hh) - 20);
    ntl_console_log(ntl_ts("hist.head", [string(array_length(_hh)), string(array_length(_hh) - _s2)]));
    for (var _i = _s2; _i < array_length(_hh); _i += 1)
        ntl_console_log("  " + string(_i + 1) + ". " + string(_hh[_i]));
    ntl_console_log(ntl_t("hist.tip"));
    return 0;
}

// Debug
if (_cmd == "err" || _cmd == "ctx" || _cmd == "trace" || _cmd == "budget")
{ ntl_console_debug(_cmd, _rest); return 0; }

// Automation
if (_cmd == "run" || _cmd == "batch") { ntl_console_run(_rest); return 0; }
if (_cmd == "alias" || _cmd == "bind" || _cmd == "macro" || _cmd == "loop")
{
    // ★ Defect fix: _cmd + "_split" used to be passed uniformly, but ntl_console_auto only recognizes "alias_split"/"bind_split"
    //   and "macro"/"loop" => macro and loop received "macro_split"/"loop_split", so both commands **were registered yet could not execute**
    //   (falling all the way through to "unrecognized command"). Here we dispatch by auto's actual branch names.
    var _autoCmd = (_cmd == "alias" || _cmd == "bind") ? (_cmd + "_split") : _cmd;
    ntl_console_auto(_autoCmd, _rest);
    return 0;
}
if (_cmd == "sleep")
{
    // ★ Defect 4 fix: in interactive mode this used to print only one line, "sleep is only available in autorun scripts".
    //   Now sleep <frames> <command> really defers execution (reusing global.ntl_script_queue, driven every frame by power_tick).
    var _sa = ntl_live_split_args(_rest);
    if (array_length(_sa) < 1) { ntl_console_log(ntl_t("exec.sleep_u")); return 0; }
    var _fr = real(string(_sa[0]));
    if (!is_real(_fr) || _fr <= 0 || _fr > 36000) { ntl_console_log(ntl_t("exec.sleep_range")); return 0; }
    var _after = string_trim(string_delete(_rest, 1, string_length(string(_sa[0]))));
    if (_after == "")
    {
        ntl_console_log(ntl_t("out.tip") + ntl_t("exec.sleep_hint"));
        return 0;
    }
    if (!variable_global_exists("ntl_script_queue")) global.ntl_script_queue = [];
    array_push(global.ntl_script_queue, [round(_fr), _after]);
    ntl_console_log(ntl_ts("exec.slept", [string(round(_fr)), _after]));
    return 0;
}

// ---------- 2.5) Power commands (player-facing + developer-facing) ----------
if (ntl_console_power(_cmd, _rest)) return 0;

// ---------- 3) mod commands (with namespace prefix) ----------
if (variable_global_exists("ntl_console_cmds") && ds_map_exists(global.ntl_console_cmds, _cmd))
{
    var _rec = ds_map_find_value(global.ntl_console_cmds, _cmd);
    if (!is_real(_rec) || !ds_exists(_rec, ds_type_map)) return 0;
    var _scope = string(ds_map_find_value(_rec, "scope"));
    if (_scope == "mod")
    {
        ntl_console_run_mod_cmd(_rec, _cmd, _rest);
        return 0;
    }
    var _fn = ds_map_find_value(_rec, "fn");
    if (is_real(_fn) && _fn != -1) { script_execute(_fn, _rest); return 0; }
}

// ---------- 3.5) Case tolerance (uppercase input such as Mods / HELP) ----------
// ★ Anti-usability fix: command names were case-sensitive, so typing "Mods" gave only "unrecognized command" with no clue at all.
//   Retry in lowercase only for **built-in** commands; mod commands carry a "modid:cmd" prefix where case may be meaningful, so they are left alone.
var _lc = string_lower(_cmd);
if (_lc != _cmd && variable_global_exists("ntl_console_cmds") && ds_map_exists(global.ntl_console_cmds, _lc))
{
    var _rec2 = ds_map_find_value(global.ntl_console_cmds, _lc);
    if (is_real(_rec2) && ds_exists(_rec2, ds_type_map) && string(ds_map_find_value(_rec2, "scope")) == "builtin")
    {
        ntl_console_log(ntl_ts("msg.case_fix", [_cmd, _lc]));
        ntl_console_exec(_lc + ((_rest != "") ? (" " + _rest) : ""));
        return 0;
    }
}

// ---------- 4) Unrecognized: suggest the closest command (★ no implicit evaluation; eval is the only evaluation entry) ----------
if (string_length(_line) > 0)
{
    ntl_console_log("[" + ntl_t("msg.unknown") + "] " + _cmd);
    ntl_console_log("  · " + ntl_t("msg.see_help"));
    ntl_console_log("  · " + ntl_t("msg.mod_prefix"));
    ntl_console_log("  · " + ntl_t("msg.try_eval") + _line);
    // ★ Anti-usability fix: a typo used to yield only "unrecognized", with no clue whatsoever.
    if (variable_global_exists("ntl_console_cmds"))
    {
        var _keys = ntl_dsmap_keys(global.ntl_console_cmds);
        var _best = "";
        var _bestSc = 0;
        for (var _ki = 0; _ki < array_length(_keys); _ki += 1)
        {
            var _kk = string(_keys[_ki]);
            if (string_pos(":", _kk) > 0) continue;   // mod namespace commands do not take part
            var _sc2 = ntl_console_similar(_cmd, _kk);
            if (_sc2 > _bestSc) { _bestSc = _sc2; _best = _kk; }
        }
        if (_best != "" && _bestSc >= 3) ntl_console_log("  · " + ntl_ts("msg.did_you_mean", [_best]));
    }
}

}
catch (e)
{
    // ★ Readability fix (measured 2026-09-28): the exception struct used to be string()'d directly, scrolling through 8 lines of JSON at once.
    //   Now it prints only one message line + one "details in the log" hint line; the full stack still goes into dr-api.log.
    ntl_console_log(ntl_ts("msg.cmd_error", [ntl_err_text(e)]));
    ntl_console_log(ntl_t("msg.cmd_error_hint"));
    ntl_log("console", "[ntl] Command execution error (caught; the game keeps running): " + string(e));
}
return 0;
