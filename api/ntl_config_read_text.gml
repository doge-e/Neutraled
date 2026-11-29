/// ntl_config_read_text(path) -- read the text back verbatim (returns "" when the file is missing or the read fails)
var _path = string(argument[0]);
if (_path == "" || !file_exists(_path)) return "";
var _txt = "";
try
{
    var _f = file_text_open_read(_path);
    while (!file_text_eof(_f))
    {
        _txt += file_text_read_string(_f);
        file_text_readln(_f);
        if (!file_text_eof(_f)) _txt += chr(10);
    }
    file_text_close(_f);
}
catch (e)
{
    ntl_log("cfg", "[Warning] Read failed: " + _path + " -> " + string(e));
    return "";
}
return _txt;
