// ntl_console_log(text [, force]) -- output to the console panel (split on newlines, multiple lines never overlap)
// optional force=1: output regardless of the current log filter (the filter command's own echo uses it)
var _text = string(argument[0]);
var _force = (argument_count > 1 && argument[1] == 1) ? 1 : 0;

// ★ F5 wires up ntl_console_line_pass: the mode set by the filter command actually takes effect here
//   (previously filter only wrote a global with no filtering point at all, so it was silently a no-op)
if (_force == 0 && ntl_console_line_pass(_text) == 0) return 0;

if (!variable_global_exists("ntl_console_lines")) global.ntl_console_lines = ds_list_create();

var _parts = string_split(_text, chr(10));
var _n = 0;
// ★ usability fix: lines wider than the panel are **silently clipped** at the right edge (the user never sees the end of a long path or long hint).
//   here long lines are wrapped using the character widths cached from the screen before they are stored -- scrolling, line numbers and the save export all keep 1 line = 1 entry.
var _ww = variable_global_exists("ntl_console_wrap_w") ? global.ntl_console_wrap_w : 0;
var _wa = variable_global_exists("ntl_cw_ascii") ? global.ntl_cw_ascii : 0;
var _wc = variable_global_exists("ntl_cw_cjk") ? global.ntl_cw_cjk : 0;
for (var _i = 0; _i < array_length(_parts); _i += 1)
{
    var _ln = string(_parts[_i]);
    if (_ww <= 0 || _wa <= 0 || _wc <= 0 || string_length(_ln) <= 0)
    {
        ds_list_add(global.ntl_console_lines, _ln);
        _n += 1;
        continue;
    }
    var _cur = "";
    var _curw = 0;
    var _lnn = string_length(_ln);
    for (var _ci = 1; _ci <= _lnn; _ci += 1)
    {
        var _ch = string_char_at(_ln, _ci);
        var _cwd = (ord(_ch) > 127) ? _wc : _wa;
        if (_curw + _cwd > _ww && string_length(_cur) > 0)
        {
            ds_list_add(global.ntl_console_lines, _cur);
            _n += 1;
            _cur = "";
            _curw = 0;
        }
        _cur += _ch;
        _curw += _cwd;
    }
    ds_list_add(global.ntl_console_lines, _cur);
    _n += 1;
}

// ★ fix for the user's main complaint: the buffer grew from 400 to 20000 lines -- now that commands like api/mods/objs are no longer capped,
//   several thousand lines in one output is normal, and 400 lines would push away the very beginning the user wants to read.
//   the cap is kept (to stop memory blow-up); dropped entries are counted in global.ntl_console_dropped and shown by the title line and the export header.
if (!variable_global_exists("ntl_console_dropped")) global.ntl_console_dropped = 0;
while (ds_list_size(global.ntl_console_lines) > 20000)
{
    ds_list_delete(global.ntl_console_lines, 0);
    global.ntl_console_dropped += 1;
}
// when new content arrives: follow it automatically while at the bottom; **if already scrolled up, pin the viewport**
//   (scroll is "lines from the bottom"; without adding to it every new line would shift the view up one line -- that was the "scrolling is broken" bug)
var _added = (_n <= 0) ? 1 : _n;
if (variable_global_exists("ntl_console_autoscroll") && global.ntl_console_autoscroll == 1) global.ntl_console_scroll = 0;
else if (variable_global_exists("ntl_console_scroll")) global.ntl_console_scroll += _added;

return 0;
