/// ntl_dir_list(path) -- list the names of subdirectories under a directory
/// Note: GM's file_find_first has limited support for absolute paths, so several attempts are made here
var _p = string(argument[0]);
var _out = [];
if (!directory_exists(_p)) return _out;

// Attempt 1: absolute path + fa_directory
var _f = file_find_first(_p + "*", fa_directory);
while (_f != "" && _f != -1)
{
    if (_f != "." && _f != "..") array_push(_out, _f);
    _f = file_find_next();
}
file_find_close();

// Attempt 2: if there is no result, switch to the form with a trailing slash
if (array_length(_out) == 0)
{
    var _p2 = _p;
    if (string_copy(_p2, string_length(_p2), 1) != "/") _p2 += "/";
    var _f2 = file_find_first(_p2 + "*", fa_directory);
    while (_f2 != "" && _f2 != -1)
    {
        if (_f2 != "." && _f2 != "..") array_push(_out, _f2);
        _f2 = file_find_next();
    }
    file_find_close();
}

// Attempt 3: no attribute restriction
if (array_length(_out) == 0)
{
    var _f3 = file_find_first(_p + "*", 0);   // ★ fa_none does not exist in this run time, use 0
    while (_f3 != "" && _f3 != -1)
    {
        var _full = _p + _f3;
        if (directory_exists(_full)) array_push(_out, _f3);
        _f3 = file_find_next();
    }
    file_find_close();
}

return _out;
