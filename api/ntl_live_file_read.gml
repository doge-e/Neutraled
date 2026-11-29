/// ntl_live_file_read -- legacy script (one same-name script resource per function)
var _path = argument[0];
    if (!file_exists(_path)) return "";
    var _f = file_text_open_read(_path);
    var _out = "";
    while (!file_text_eof(_f))
    {
        _out += file_text_read_string(_f);
        file_text_readln(_f);
        if (!file_text_eof(_f)) _out += chr(10);
    }
    file_text_close(_f);
    // ★ strip the UTF-8 BOM (U+FEFF): 23 of the 74 mod leaves on this machine have a BOM in mod.json
    //   (PowerShell 5.1's Set-Content -Encoding utf8 and the legacy .NET UTF8 encoder both write a BOM),
    //   json_parse throws outright on a BOM → that mod silently disappears (the old catch only did continue).
    if (string_length(_out) > 0 && ord(string_char_at(_out, 1)) == 65279) _out = string_delete(_out, 1, 1);
    return _out;
