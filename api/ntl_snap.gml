/// ntl_snap(op, [arg]) -- "plot snapshot": save the plot state at the moment a room is entered, so warp restores it automatically
/// op = "save" [tag] | "load" <tag> | "applyroom" <roomIdx> | "list" | "auto" [on|off] | "tick" | "status"
///
/// ★ Why this is needed (requested by the user on 2026-11-17): warp only does room_goto and **does not replay plot initialization**,
///   so a room you jump into is often "visible but unplayable" -- its objects read global.plot / global.flag[] in Create/Step,
///   get stale values or 0, which at best means an empty scene and at worst a Code Error (measured on 8 ch1 rooms).
///   Static analysis cannot work out "what each room should set": plot assignments are mostly scattered across conditional branches in the Step events of various objects
///   (in 137 ch1 rooms measured, only 13 have a plot constant in an object Create event, and almost all of those are unrelated branches).
///   So we switched to **in-game capture**: play through the plot normally, and save the plot state of the moment each time a new room is entered,
///   then when warping to that room later, apply this state first and switch rooms afterwards.
///
/// ★ Snapshot content = ntl_agent_state() (the same JSON: plot / full flags table / party / charSlots / items / darkzone).
///   Directory: <agent>/snap/<tag>.json (pure ASCII, Chinese already escaped as \uXXXX).
///   ⚠ Like the agent directory it is subject to the GM file sandbox (see AGENT_PROTOCOL §8 item 12): in the root stage it lands in
///     %LOCALAPPDATA%\DELTARUNE\Neutraled\agent\snap\, in the chapter stage it lands in the game root.
var _op = string_lower(string_trim(string(argument[0])));
var _arg = "";
if (argument_count > 1) _arg = string(argument[1]);

// ★ Snapshot directories are isolated per chapter (2026-11-18 fix for the cross-chapter contamination bug): under one snap/ directory,
//   ch1's room_2.json and ch4's room_2.json are different rooms; the old implementation named them flat by room resource index
//   -> a chapter run later could never read its own snapshots and would use another chapter's. Now always <agent>/snap/ch<N>/.
var _snapChTag = "ch0";
if (variable_global_exists("chapter")) _snapChTag = "ch" + string(real(global.chapter));
var _snapRoot = ntl_agent_dir() + "snap/" + _snapChTag + "/";

if (!variable_global_exists("ntl_snap_auto"))
{
    global.ntl_snap_auto = 1;      // On by default: auto-save one copy each time a new room is entered (silently skipped on write failure)
    global.ntl_snap_last = -1;
    global.ntl_snap_n = 0;
    global.ntl_snap_reject = 0;    // Number of times application was refused due to a chapter mismatch (see the load branch)
    global.ntl_snap_reject_room = -1;
}

// ---- Directory and file names ----
if (_op == "dir") return _snapRoot;

// ---- Safe tag: keep only alphanumerics and underscore to prevent path traversal ----
if (_op == "save")
{
    var _tag = string_trim(_arg);
    if (_tag == "") _tag = "room_" + string(room);
    var _safe = "";
    var _len = string_length(_tag);
    for (var _i = 1; _i <= _len; _i += 1)
    {
        var _ch = string_char_at(_tag, _i);
        if ((_ch >= "a" && _ch <= "z") || (_ch >= "A" && _ch <= "Z") || (_ch >= "0" && _ch <= "9") || _ch == "_" || _ch == "-")
        {
            _safe += _ch;
        }
        else _safe += "_";
    }
    var _json = ntl_agent_state();
    var _okS = ntl_agent_write(_snapRoot + _safe + ".json", _json);
    if (_okS == 1) global.ntl_snap_n += 1;
    return _okS;
}

// ---- Apply a snapshot (plot state only; does not touch msg / room instances) ----
if (_op == "load")
{
    var _tag2 = string_trim(_arg);
    if (_tag2 == "") return 0;
    var _path = _snapRoot + _tag2 + ".json";
    if (!file_exists(_path)) return 0;
    var _txt = ntl_config_read_text(_path);
    if (string_length(_txt) < 2) return 0;
    var _j = undefined;
    try { _j = json_parse(_txt); } catch (e_js) { return 0; }
    if (!is_struct(_j)) return 0;
    var _n = 0;
    // Plot point
    if (variable_struct_exists(_j, "plot") && variable_global_exists("plot"))
    {
        global.plot = real(_j.plot); _n += 1;
    }
    if (variable_struct_exists(_j, "darkzone") && variable_global_exists("darkzone"))
    {
        global.darkzone = real(_j.darkzone); _n += 1;
    }
    // ★ Chapter consistency check (2026-11-18 fix for the cross-chapter contamination bug):
    // Snapshot file names use the room resource index (room_<idx>.json) and the directory is shared across chapters,
    // so snapshots left behind after running ch1/ch2 get wrongly applied while traversing ch4/ch5.
    // Worse still, the old code unconditionally did global.chapter = the snapshot's chapter number here -> afterwards, in the new room,
    // object Create events took the wrong chapter branch (measured: obj_mainchara's tower_shake_xoffset is only assigned in
    // if (global.chapter == 4) -> Code Error throughout ch4).
    // A chapter mismatch refuses the application outright (equivalent to a bare warp; the caller decides whether to continue).
    if (variable_struct_exists(_j, "chapter"))
    {
        var _snapCh = real(_j.chapter);
        var _curCh = variable_global_exists("chapter") ? real(global.chapter) : _snapCh;
        if (_snapCh != _curCh)
        {
            global.ntl_snap_reject += 1;
            global.ntl_snap_reject_room = room;
            return 0;
        }
    }
    // Full flags table (only the intersection is copied on a length mismatch; the array is not rebuilt)
    if (variable_struct_exists(_j, "flags") && variable_global_exists("flag"))
    {
        var _fl = _j.flags;
        if (is_array(_fl))
        {
            var _fn = array_length(_fl);
            var _cur = array_length(global.flag);
            for (var _fi = 0; _fi < _fn; _fi += 1)
            {
                if (_fi < _cur) global.flag[_fi] = real(_fl[_fi]);
            }
            _n += 1;
        }
    }
    // Party HP
    if (variable_struct_exists(_j, "party") && variable_global_exists("hp"))
    {
        var _pa = _j.party;
        if (is_array(_pa))
        {
            var _pn = array_length(_pa);
            for (var _pi = 0; _pi < _pn; _pi += 1)
            {
                var _one = _pa[_pi];
                if (is_struct(_one) && variable_struct_exists(_one, "id"))
                {
                    var _slot = real(_one.id);
                    if (_slot >= 0 && _slot < array_length(global.hp)) global.hp[_slot] = real(_one.hp);
                    if (variable_global_exists("maxhp") && _slot < array_length(global.maxhp)) global.maxhp[_slot] = real(_one.maxhp);
                }
            }
            _n += 1;
        }
    }
    // Character slots
    if (variable_struct_exists(_j, "charSlots") && variable_global_exists("char"))
    {
        var _cs = _j.charSlots;
        if (is_array(_cs))
        {
            var _cn = array_length(_cs);
            for (var _ci = 0; _ci < _cn; _ci += 1)
            {
                if (_ci < array_length(global.char)) global.char[_ci] = real(_cs[_ci]);
            }
            _n += 1;
        }
    }
    // Weapon / armor / items
    if (variable_struct_exists(_j, "weapons") && variable_global_exists("weapon"))
    {
        var _wp = _j.weapons;
        if (is_array(_wp))
        {
            var _wn = array_length(_wp);
            for (var _wi = 0; _wi < _wn; _wi += 1)
            {
                if (_wi < array_length(global.weapon)) global.weapon[_wi] = real(_wp[_wi]);
            }
            _n += 1;
        }
    }
    if (variable_struct_exists(_j, "armors") && variable_global_exists("armor"))
    {
        var _am = _j.armors;
        if (is_array(_am))
        {
            var _an = array_length(_am);
            for (var _ai = 0; _ai < _an; _ai += 1)
            {
                if (_ai < array_length(global.armor)) global.armor[_ai] = real(_am[_ai]);
            }
            _n += 1;
        }
    }
    if (variable_struct_exists(_j, "items") && variable_global_exists("item"))
    {
        var _it = _j.items;
        if (is_array(_it))
        {
            var _itn = array_length(_it);
            for (var _ii = 0; _ii < _itn; _ii += 1)
            {
                var _io = _it[_ii];
                if (is_struct(_io) && variable_struct_exists(_io, "slot"))
                {
                    var _st = real(_io.slot);
                    if (_st >= 0 && _st < array_length(global.item)) global.item[_st] = real(_io.id);
                }
            }
            _n += 1;
        }
    }
    return _n;
}

// ---- Full restore: plot state + room + player coordinates (the "game state snapshot" requested by the user on 2026-11-18) ----
// Difference from load: load only applies the plot state and stays put, so you have to warp yourself; restore returns in one step to
// "a room + coordinates + the plot/flags/party of that moment", and it even works right after restarting the game,
// without replaying "chapter select -> make vessel -> name -> intro dialogue".
if (_op == "restore" || _op == "resume")
{
    var _tagR = string_trim(_arg);
    if (_tagR == "") _tagR = "room_" + string(room);
    var _pathR = _snapRoot + _tagR + ".json";
    if (!file_exists(_pathR)) return 0;
    var _txtR = ntl_config_read_text(_pathR);
    if (string_length(_txtR) < 2) return 0;
    var _jR = undefined;
    try { _jR = json_parse(_txtR); } catch (e_r) { return 0; }
    if (!is_struct(_jR)) return 0;
    if (!variable_struct_exists(_jR, "roomIdx")) return 0;
    var _ridR = real(_jR.roomIdx);
    if (_ridR < 0) return 0;
    // Apply the plot state first (load does the chapter consistency check internally and exits with -1 on mismatch without touching the room)
    var _ap = ntl_snap("load", _tagR);
    if (_ap <= 0) return -1;
    // Player position: place it only after the room instances are created (see tick pending below)
    if (variable_struct_exists(_jR, "player") && is_struct(_jR.player))
    {
        if (variable_struct_exists(_jR.player, "x") && variable_struct_exists(_jR.player, "y"))
        {
            global.ntl_snap_pend = 1;
            global.ntl_snap_pend_x = real(_jR.player.x);
            global.ntl_snap_pend_y = real(_jR.player.y);
            global.ntl_snap_pend_wait = 3;
        }
    }
    room_goto(_ridR);
    return 1;
}

// ---- Apply by room number (used by warp): apply if a snapshot exists, return 1/0 ----
if (_op == "applyroom")
{
    if (string_trim(_arg) == "") return 0;
    var _rid = real(_arg);
    var _rpath = _snapRoot + "room_" + string(_rid) + ".json";
    if (!file_exists(_rpath)) return 0;
    var _r = ntl_snap("load", "room_" + string(_rid));
    return (_r > 0) ? 1 : 0;
}

// ---- List existing snapshots ----
if (_op == "list")
{
    ntl_ensure_dir(_snapRoot + "tmp.json");
    var _out = "";
    try
    {
        var _i2 = 0;
        var _nm = file_find_first(_snapRoot + "*.json", 0);
        while (_nm != "")
        {
            _out += ((_out == "") ? "" : ",") + string(_nm);
            _i2 += 1;
            if (_i2 > 400) break;
            _nm = file_find_next();
        }
        file_find_close();
    }
    catch (e_ls) { _out = ""; }
    return _out;
}

// ---- Auto-capture switch ----
if (_op == "auto")
{
    var _a = string_lower(string_trim(_arg));
    if (_a == "off" || _a == "0") global.ntl_snap_auto = 0;
    else global.ntl_snap_auto = 1;
    return global.ntl_snap_auto;
}
if (_op == "status") return global.ntl_snap_auto;

// ---------- tick: every frame (called from ntl_console_power_tick) ----------
if (_op != "tick") return 0;

// After restore, put the player back at the snapshot coordinates: must wait until the room instances are created (on the room_goto frame there is no
// obj_mainchara yet), and must avoid the player coordinate initialization in the room's Create, so wait 3 frames.
if (variable_global_exists("ntl_snap_pend") && global.ntl_snap_pend == 1)
{
    if (!variable_global_exists("ntl_snap_pend_wait")) global.ntl_snap_pend_wait = 0;
    if (global.ntl_snap_pend_wait > 0) global.ntl_snap_pend_wait -= 1;
    else
    {
        var _pobj = asset_get_index("obj_mainchara");
        if (_pobj >= 0)
        {
            var _pinstR = instance_find(_pobj, 0);
            if (_pinstR != noone)
            {
                _pinstR.x = global.ntl_snap_pend_x;
                _pinstR.y = global.ntl_snap_pend_y;
                global.ntl_snap_pend = 0;
            }
        }
    }
}

if (global.ntl_snap_auto != 1) return 0;
if (room < 0) return 0;
if (room == global.ntl_snap_last) return 0;
global.ntl_snap_last = room;
var _tagA = "room_" + string(room);
var _pA = _snapRoot + _tagA + ".json";
if (!file_exists(_pA))
{
    ntl_snap("save", _tagA);
}
return 0;
