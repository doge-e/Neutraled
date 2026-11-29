/// ntl_console_dry(rest) -- dry [on|off]: dry-run (rehearsal) switch for destructive commands
///   ★ anti-usability fix (suggested by the user): goto / loadmap / warp / spawn / destroy / setvar / setflag
///   used to take effect the moment you typed them (destroy could wipe out dozens of instances at once), with no way to preview "what would happen".
///   with dry-run on, these commands still validate their arguments (a missing room or object still errors out),
///   but they only print "about to execute ..." and change not a single byte of game state.
var _rest = string_lower(string_trim(string(argument[0])))
if (!variable_global_exists("ntl_console_dry")) global.ntl_console_dry = 0;

if (_rest == "on" || _rest == "1" || _rest == "true" || _rest == "yes")
{
    global.ntl_console_dry = 1;
    ntl_console_log(ntl_t("dry.on"));
    ntl_console_log(ntl_t("dry.list"));
    return 0;
}

if (_rest == "off" || _rest == "0" || _rest == "false" || _rest == "no")
{
    global.ntl_console_dry = 0;
    ntl_console_log(ntl_t("dry.off"));
    return 0;
}

if (_rest == "" || _rest == "status")
{
    if (global.ntl_console_dry)
    {
        ntl_console_log(ntl_t("dry.on"));
        ntl_console_log(ntl_t("dry.list"));
    }
    else ntl_console_log(ntl_t("dry.off"));
    ntl_console_log(ntl_t("dry.usage"));
    return 0;
}

ntl_console_log(ntl_t("dry.usage"));
return 0;
