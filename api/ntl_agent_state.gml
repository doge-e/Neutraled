/// ntl_agent_state() -- produce a one-line compact JSON state snapshot (pure ASCII, Chinese already escaped as \uXXXX)
/// Join convention: every segment starts with "," and string_delete removes the first character at the end, avoiding the "does the first field have a comma" branch.
/// Every global read has an existence guard; ★ never call string() on an array (the p0-state report: real(array) kills the process outright,
/// and try/catch in per-frame events cannot catch it).
var _sb = "";
_sb += "," + ntl_agent_kv("frame", string(global.ntl_agent_frame));
_sb += "," + ntl_agent_kv("boot", ntl_agent_esc(global.ntl_agent_boot));

var _scope = "?";
try { _scope = ntl_product_scope(); } catch (e_scope) { _scope = "?"; }
_sb += "," + ntl_agent_kv("scope", ntl_agent_esc(_scope));
_sb += "," + ntl_agent_kv("room", ntl_agent_esc(room_get_name(room)));
_sb += "," + ntl_agent_kv("roomIdx", string(room));
_sb += "," + ntl_agent_kv("roomW", string(room_width));
_sb += "," + ntl_agent_kv("roomH", string(room_height));
_sb += "," + ntl_agent_kv("instances", string(instance_count));

var _paused = 0;
if (variable_global_exists("ntl_paused")) _paused = global.ntl_paused;
_sb += "," + ntl_agent_kv("paused", string(_paused));
_sb += "," + ntl_agent_kv("exclusive", string(global.ntl_agent_exclusive));
_sb += "," + ntl_agent_kv("fps", string(game_get_speed(gamespeed_fps)));

var _oi = asset_get_index("obj_mainchara");
var _pinst = noone;
if (_oi >= 0) _pinst = instance_find(_oi, 0);
if (_pinst != noone && instance_exists(_pinst))
{
    var _pj = "";
    _pj += "," + ntl_agent_kv("x", string(round(_pinst.x)));
    _pj += "," + ntl_agent_kv("y", string(round(_pinst.y)));
    _pj += "," + ntl_agent_kv("obj", ntl_agent_esc(object_get_name(_pinst.object_index)));
    _sb += "," + ntl_agent_kv("player", "{" + string_delete(_pj, 1, 1) + "}");
}

// --- Party: hp/maxhp indexed by char id; only global.char[slot] stores the char id (0 = empty slot) ---
if (variable_global_exists("hp"))
{
    var _pj2 = "";
    var _hn = array_length(global.hp);
    for (var _i = 0; _i < _hn; _i += 1)
    {
        var _mhp = 0;
        if (variable_global_exists("maxhp") && _i < array_length(global.maxhp)) _mhp = global.maxhp[_i];
        _pj2 += ",{" + ntl_agent_kv("id", string(_i)) + "," + ntl_agent_kv("hp", string(global.hp[_i])) + "," + ntl_agent_kv("maxhp", string(_mhp)) + "}";
    }
    if (string_length(_pj2) > 0) _sb += "," + ntl_agent_kv("party", "[" + string_delete(_pj2, 1, 1) + "]");
}
if (variable_global_exists("char"))
{
    var _cj0 = "";
    for (var _ci = 0; _ci < array_length(global.char); _ci += 1) _cj0 += "," + string(global.char[_ci]);
    if (string_length(_cj0) > 0) _sb += "," + ntl_agent_kv("charSlots", "[" + string_delete(_cj0, 1, 1) + "]");
}

if (variable_global_exists("item"))
{
    var _ij = "";
    var _in = array_length(global.item);
    for (var _j = 0; _j < _in; _j += 1)
    {
        if (global.item[_j] != 0) _ij += ",{" + ntl_agent_kv("slot", string(_j)) + "," + ntl_agent_kv("id", string(global.item[_j])) + "}";
    }
    _sb += "," + ntl_agent_kv("items", "[" + (string_length(_ij) > 0 ? string_delete(_ij, 1, 1) : "") + "]");
}
if (variable_global_exists("weapon"))
{
    var _wj = "";
    for (var _k = 0; _k < array_length(global.weapon); _k += 1) _wj += "," + string(global.weapon[_k]);
    _sb += "," + ntl_agent_kv("weapons", "[" + string_delete(_wj, 1, 1) + "]");
}
if (variable_global_exists("armor"))
{
    var _aj = "";
    for (var _l = 0; _l < array_length(global.armor); _l += 1) _aj += "," + string(global.armor[_l]);
    _sb += "," + ntl_agent_kv("armors", "[" + string_delete(_aj, 1, 1) + "]");
}

// --- Plot display slots (space padding must be filtered out, otherwise msg is full of " ") ---
if (variable_global_exists("msg"))
{
    var _mj = "";
    for (var _m = 0; _m < array_length(global.msg); _m += 1)
    {
        var _tv = string(global.msg[_m]);
        if (string_trim(_tv) != "") _mj += "," + ntl_agent_esc(_tv);
    }
    _sb += "," + ntl_agent_kv("msg", "[" + (string_length(_mj) > 0 ? string_delete(_mj, 1, 1) : "") + "]");
}
if (variable_global_exists("choicemsg"))
{
    var _cj = "";
    for (var _c2 = 0; _c2 < array_length(global.choicemsg); _c2 += 1)
    {
        var _cv = string(global.choicemsg[_c2]);
        if (string_trim(_cv) != "") _cj += "," + ntl_agent_esc(_cv);
    }
    _sb += "," + ntl_agent_kv("choice", "[" + (string_length(_cj) > 0 ? string_delete(_cj, 1, 1) : "") + "]");
}

// --- Full flags table ---
if (variable_global_exists("flag"))
{
    var _fn = array_length(global.flag);
    _sb += "," + ntl_agent_kv("flagLen", string(_fn));
    var _fj = "";
    for (var _f = 0; _f < _fn; _f += 1) _fj += "," + string(global.flag[_f]);
    _sb += "," + ntl_agent_kv("flags", "[" + string_delete(_fj, 1, 1) + "]");
}

if (variable_global_exists("chapter")) _sb += "," + ntl_agent_kv("chapter", string(global.chapter));
if (variable_global_exists("darkzone")) _sb += "," + ntl_agent_kv("darkzone", string(global.darkzone));
if (variable_global_exists("plot")) _sb += "," + ntl_agent_kv("plot", string(global.plot));
if (variable_global_exists("name")) _sb += "," + ntl_agent_kv("name", ntl_agent_esc(string(global.name)));

if (variable_global_exists("monstertype"))
{
    var _mtj = "";
    var _mtn = array_length(global.monstertype);
    for (var _mt = 0; _mt < _mtn; _mt += 1)
    {
        var _mv = global.monstertype[_mt];
        if (_mv > 0) _mtj += "," + string(_mv);
    }
    _sb += "," + ntl_agent_kv("monsters", "[" + (string_length(_mtj) > 0 ? string_delete(_mtj, 1, 1) : "") + "]");
}

return "{" + string_delete(_sb, 1, 1) + "}";
