/// ntl_kb_scan() -- scan key by key for characters newly entered this frame (returns a string)
/// ⚠️ Key point: DELTARUNE may call keyboard_clear_all every frame, which wipes GM's key state,
///    so always use **keyboard_check_direct** (reads the hardware state directly, cannot be wiped).
///    To get "pressed once" semantics, global.ntl_kb_prev records the previous frame's state.
if (!variable_global_exists("ntl_kb_prev")) global.ntl_kb_prev = ds_map_create();
var _prev = global.ntl_kb_prev;

// ntl_kb_scan(true) = only reset the state, return no characters (called every frame while the console is closed,
// so the first frame after opening the console does not misread "keys held at that moment" as new input)
// ★ Game not in the foreground -> also takes the "reset only" path: produces no characters.
//   Reason: keyboard_check_direct is hardware state, so typing in another window while the game is in the background still gets read in
//   (measured by the user: "console input writes in input from outside the game"). While unfocused it only syncs prev, so no keys are replayed on return.
var _resetOnly = ((argument_count > 0) && (argument[0] == true)) || (ntl_has_focus() == 0);
if (_resetOnly)
{
    // ⚠️ Do not clear prev! Otherwise the first frame after opening the console treats all "keys held at that moment" as new input.
    //    Correct approach: record the state of every current key into prev so the first frame has _was == _now (no trigger).
    var _allKeys = [113, vk_escape, vk_enter, vk_backspace, vk_space, vk_shift, vk_rshift, vk_control,
                    vk_left, vk_right, vk_up, vk_down, vk_tab];
    for (var _rk = ord("A"); _rk <= ord("Z"); _rk += 1) array_push(_allKeys, _rk);
    for (var _rd = ord("0"); _rd <= ord("9"); _rd += 1) array_push(_allKeys, _rd);
    for (var _rs = 0; _rs < 10; _rs += 1) array_push(_allKeys, vk_numpad0 + _rs);
    for (var _ri = 0; _ri < array_length(_allKeys); _ri += 1)
    {
        var _kk = string(_allKeys[_ri]);
        var _now = keyboard_check_direct(_allKeys[_ri]);
        if (ds_map_exists(_prev, _kk)) ds_map_replace(_prev, _kk, _now);
        else ds_map_add(_prev, _kk, _now);
    }
    // ★ Punctuation keys (OEM VK 0xBA-0xDE + space) use the "s"+vk key name in the character scan,
    //   so it must be synced under the same names, or punctuation held while the console is open gets misread as new input on the next frame.
    var _symRst = [vk_space, 0xBD, 0xBB, 0xDB, 0xDD, 0xBA, 0xBC, 0xBE, 0xBF, 0xDC, 0xC0, 0xDE];
    for (var _rx = 0; _rx < array_length(_symRst); _rx += 1)
    {
        var _xk = "s" + string(_symRst[_rx]);
        var _xv = keyboard_check_direct(_symRst[_rx]);
        if (ds_map_exists(_prev, _xk)) ds_map_replace(_prev, _xk, _xv);
        else ds_map_add(_prev, _xk, _xv);
    }
    var _hold2 = variable_global_exists("ntl_kb_hold") ? global.ntl_kb_hold : undefined;
    if (_hold2 != undefined && is_real(_hold2)) ds_map_clear(_hold2);
    return "";
}

var _out = "";
var _shift = keyboard_check_direct(vk_shift) || keyboard_check_direct(vk_rshift);

// ---- letters A-Z ----
var _upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
var _lower = "abcdefghijklmnopqrstuvwxyz";
for (var _i = 0; _i < 26; _i += 1)
{
    var _k = ord("A") + _i;
    var _ks = string(_k);
    var _now = keyboard_check_direct(_k);
    var _was = ds_map_exists(_prev, _ks) ? ds_map_find_value(_prev, _ks) : 0;
    if (_now != _was)
    {
        if (ds_map_exists(_prev, _ks)) ds_map_replace(_prev, _ks, _now);
        else ds_map_add(_prev, _ks, _now);
    }
    if (_now && !_was) _out += string_char_at(_shift ? _upper : _lower, _i + 1);
}

// ---- digits 0-9 ----
var _digits = "0123456789";
var _sym = ")!@#$%^&*(";
for (var _d = 0; _d < 10; _d += 1)
{
    var _kd = ord("0") + _d;
    var _kds = string(_kd);
    var _nd = keyboard_check_direct(_kd);
    var _wd = ds_map_exists(_prev, _kds) ? ds_map_find_value(_prev, _kds) : 0;
    if (_nd != _wd)
    {
        if (ds_map_exists(_prev, _kds)) ds_map_replace(_prev, _kds, _nd);
        else ds_map_add(_prev, _kds, _nd);
    }
    if (_nd && !_wd) _out += string_char_at(_shift ? _sym : _digits, _d + 1);
}

// ---- numpad digits ----
for (var _n = 0; _n < 10; _n += 1)
{
    var _kn = vk_numpad0 + _n;
    var _kns = "np" + string(_n);
    var _nn = keyboard_check_direct(_kn);
    var _wn = ds_map_exists(_prev, _kns) ? ds_map_find_value(_prev, _kns) : 0;
    if (_nn != _wn)
    {
        if (ds_map_exists(_prev, _kns)) ds_map_replace(_prev, _kns, _nn);
        else ds_map_add(_prev, _kns, _nn);
    }
    if (_nn && !_wn) _out += string_char_at(_digits, _n + 1);
}

// ---- common symbols ----
// ★★ Fix (confirmed on hardware 2026-09-28): GM's keyboard_check_direct uses **Windows VK codes** for punctuation keys,
//   not ASCII codes. In the old table ord("-")=45 / ord(".")=46 / ord("=")=61 / ord("[")=91 ... were, in the VK table, respectively
//   Insert(0x2D=45) / Delete(0x2E=46) / undefined(0x3D) / left Win(0x5B) etc.; the measured consequences:
//     · real punctuation keys (VK 0xBD minus, 0xBE period, 0xBB equals ...) **produced not a single character** --
//       the user simply could not type "_ . / + = [ ] : < > ?" in the console, so loadmap before_palace,
//       eval 1+1, whatis obj_kris and the like were all dead (caught by the user's "full console test");
//     · conversely, pressing Insert inserted "-" and Delete inserted "." (because 45/46 are those keys' VKs).
//   Now it uses the OEM VK range 0xBA-0xDE and adds the three keys \ \` '.
var _symKeys = [vk_space, 0xBD, 0xBB, 0xDB, 0xDD, 0xBA, 0xBC, 0xBE, 0xBF, 0xDC, 0xC0, 0xDE];
var _symNorm = [" ", "-", "=", "[", "]", ";", ",", ".", "/", chr(92), chr(96), chr(39)];
var _symShft = [" ", "_", "+", "{", "}", ":", "<", ">", "?", chr(124), chr(126), chr(34)];
for (var _s = 0; _s < array_length(_symKeys); _s += 1)
{
    var _kk = _symKeys[_s];
    var _kks = "s" + string(_kk);
    var _nk = keyboard_check_direct(_kk);
    var _wk = ds_map_exists(_prev, _kks) ? ds_map_find_value(_prev, _kks) : 0;
    if (_nk != _wk)
    {
        if (ds_map_exists(_prev, _kks)) ds_map_replace(_prev, _kks, _nk);
        else ds_map_add(_prev, _kks, _nk);
    }
    if (_nk && !_wk) _out += _shift ? _symShft[_s] : _symNorm[_s];
}

return _out;
