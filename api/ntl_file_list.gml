/// ntl_file_list(path, pattern) -- list the files in a directory
var _p = string(argument[0]);
var _pat = (argument_count > 1) ? string(argument[1]) : "*";
var _out = [];
if (!directory_exists(_p)) return _out;

// ★ Fix: GM's file_find_next() returns -1 when done (not ""); the old code kept calling it at the end, causing an uncaught fatal error (the process vanished).
var _f = file_find_first(_p + _pat, 0);   // ★ Fix: the DR run time has no fa_none constant (reading it reports "not set before reading it"); use 0
while (_f != "" && _f != -1)
{
    array_push(_out, _f);
    _f = file_find_next();
}
file_find_close();
return _out;
