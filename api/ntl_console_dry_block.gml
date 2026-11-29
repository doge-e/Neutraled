/// ntl_console_dry_block(cmd, detail) - the common gate for destructive commands
///   Call it like this (before the step that actually changes state):
///       if (ntl_console_dry_block("warp", "jump to room " + _rn)) return 0;
///   Returns: 1 = currently in dry-run state (a preview has been printed; the caller must return immediately and not execute)
///         0 = normal state (the caller continues executing)
///   Note: argument validation must come before this call - a dry run still has to catch errors like "room does not exist".
var _cmd = string(argument[0]);
var _detail = (argument_count > 1) ? string(argument[1]) : "";
if (!variable_global_exists("ntl_console_dry")) global.ntl_console_dry = 0;
if (!global.ntl_console_dry) return 0;
ntl_console_log(ntl_ts("dry.would", [_cmd, _detail]));
ntl_console_log(ntl_t("dry.nodiff"));
return 1;
