/// ntl_modmenu_deploy() - write a redeploy request, then quit the game and leave it to the watcher process
/// This run time has **no built-in function for starting a process** (execute_program / execute_shell / os_start_process / url_open
/// do not exist in data.win's string pool), so the only option is "write the request file + game_end()", consumed by builder --watch-external.
/// ★ Write ASCII only: GM's file_text_write_string writes GBK to disk, so Chinese would come out garbled.
var _p = program_directory + "Neutraled/launch-request.json";
var _ok = false;
try
{
    var _f = file_text_open_write(_p);
    file_text_write_string(_f, "{\"action\":\"deploy\",\"name\":\"panel\"}");
    file_text_close(_f);
    _ok = true;
}
catch (e) { ntl_log("modmenu", "[Panel] Failed to write deploy request: " + string(e)); }

if (_ok)
{
    global.ntl_modmenu_msg = ntl_t("menu.deploy_req");
    global.ntl_modmenu_msg_frames = 150;
    global.ntl_modmenu_exit = 90;      // 30fps ⇒ game_end() after about 3 seconds
    ntl_log("modmenu", "[Panel] Deploy request written: " + _p);
}
else
{
    global.ntl_modmenu_msg = ntl_t("menu.deploy_fail");
    global.ntl_modmenu_msg_frames = 150;
}
return _ok ? 1 : 0;
