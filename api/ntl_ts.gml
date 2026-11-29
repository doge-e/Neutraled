/// ntl_ts(key, values) - fetch the text and replace {1}{2}{3}... with the elements of values (index 0 corresponds to {1})
///   Why not ntl_tf: ntl_tf takes its arguments as {n}{1}{2}{3} (at most 4) and is easy to misalign;
///   this function replaces in array order with no count limit; use it when rewriting console output into a "single template".
///   Usage: ntl_console_log(ntl_ts("speed.cur", [string(_cur), string(_orig)]));
var _s = ntl_t(argument[0]);
if (argument_count > 1 && is_array(argument[1]))
{
    var _a = argument[1];
    for (var _i = 0; _i < array_length(_a); _i += 1)
        _s = string_replace_all(_s, "{" + string(_i + 1) + "}", string(_a[_i]));
}
return _s;
