/// ntl_config_write_text(path, txt) - write text and verify by reading it back; returns 1 on success / 0 on failure
/// Note: the root product is affected by the GameMaker sandbox, so writing to a bundle path lands in the save area (see ntl_config_paths.gml).
var _path = string(argument[0]);
var _txt = string(argument[1]);
if (_path == "" || _txt == "") return 0;
try
{
    var _f = file_text_open_write(_path);
    file_text_write_string(_f, _txt);
    file_text_close(_f);
}
catch (e)
{
    ntl_log("cfg", "[Warning] Write failed: " + _path + " -> " + string(e));
    return 0;
}
var _chk = ntl_config_read_text(_path);
if (string_length(_chk) <= 0)
{
    ntl_log("cfg", "[Warning] Read-back empty after write: " + _path);
    return 0;
}
return 1;
