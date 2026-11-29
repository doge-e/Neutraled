/// ntl_err_text(e) -- turn an exception caught by try/catch into one readable line of text
/// Background: a GMS2 run time exception is a struct (message / longMessage / stacktrace / script / line),
///       so string(e) directly yields 8 lines of JSON, which is hard to read in the console and wastes buffer space.
///       Here message is preferred, falling back to string(e), and line breaks are folded into spaces.
var _e = argument[0];
var _m = "";
try
{
    if (is_struct(_e) && variable_struct_exists(_e, "message")) _m = string(_e.message);
}
catch (e2) { _m = ""; }
if (_m == "")
{
    try { _m = string(_e); } catch (e3) { _m = "(unreadable exception)"; }
}
_m = string_replace_all(_m, chr(13), " ");
_m = string_replace_all(_m, chr(10), " ");
while (string_pos("  ", _m) > 0) _m = string_replace_all(_m, "  ", " ");
_m = string_trim(_m);
if (_m == "") _m = "(empty exception)";
return _m;
