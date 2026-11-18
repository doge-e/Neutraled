/// ntl_snap(op, [arg]) —— 「剧情快照」：把进入某房间时的剧情状态存下来，warp 时自动补上
/// op = "save" [tag] | "load" <tag> | "applyroom" <roomIdx> | "list" | "auto" [on|off] | "tick" | "status"
///
/// ★ 为什么需要它（用户 2026-11-17 要求）：warp 只做 room_goto，**不重放剧情初始化**，
///   于是跳进去的房间常常「能看不能玩」——房间对象在 Create/Step 里读 global.plot / global.flag[]，
///   读到的是旧值或 0，轻则空场景、重则 Code Error（8 个 ch1 房间实测如此）。
///   静态分析挖不出「每个房间该设什么」：plot 赋值大多散落在各对象的 Step 事件条件分支里
///   （实测 137 个 ch1 房间里只有 13 个能在对象 Create 事件里找到 plot 常量，且几乎全是无关分支）。
///   所以改用**实机采集**：正常跑过一遍剧情，每进入一个新房间就把当时的剧情状态存一份，
///   之后 warp 到该房间时先把这份状态应用上，再切房间。
///
/// ★ 快照内容 = ntl_agent_state()（同一份 JSON：plot / flags 全表 / party / charSlots / 物品 / darkzone）。
///   目录：<agent>/snap/<tag>.json（纯 ASCII，中文已 \uXXXX 转义）。
///   ⚠ 与 agent 目录一样受 GM 文件沙箱影响（见 AGENT_PROTOCOL §8 第 12 条）：root 阶段落在
///     %LOCALAPPDATA%\DELTARUNE\Neutraled\agent\snap\，chapter 阶段落在游戏根。
var _op = string_lower(string_trim(string(argument[0])));
var _arg = "";
if (argument_count > 1) _arg = string(argument[1]);

// ★ 快照目录按章隔离（2026-11-18 修跨章污染 bug）：同一份 snap/ 目录下，
//   ch1 的 room_2.json 与 ch4 的 room_2.json 是不同房间，旧实现按 room 资源索引
//   平铺命名 ⇒ 后跑的章永远读不到自己的快照、还会误用别章的。现在一律 <agent>/snap/ch<N>/。
var _snapChTag = "ch0";
if (variable_global_exists("chapter")) _snapChTag = "ch" + string(real(global.chapter));
var _snapRoot = ntl_agent_dir() + "snap/" + _snapChTag + "/";

if (!variable_global_exists("ntl_snap_auto"))
{
    global.ntl_snap_auto = 1;      // 默认开：每进入一个新房间自动存一份（写失败就静默跳过）
    global.ntl_snap_last = -1;
    global.ntl_snap_n = 0;
    global.ntl_snap_reject = 0;    // 因章号不一致被拒绝应用的次数（见 load 分支）
    global.ntl_snap_reject_room = -1;
}

// ---- 目录与文件名 ----
if (_op == "dir") return _snapRoot;

// ---- 安全 tag：只留字母数字下划线，防止路径穿越 ----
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

// ---- 应用一份快照（只覆盖剧情量，不动 msg / 房间实例）----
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
    // 剧情点
    if (variable_struct_exists(_j, "plot") && variable_global_exists("plot"))
    {
        global.plot = real(_j.plot); _n += 1;
    }
    if (variable_struct_exists(_j, "darkzone") && variable_global_exists("darkzone"))
    {
        global.darkzone = real(_j.darkzone); _n += 1;
    }
    // ★ 章一致性校验（2026-11-18 修跨章污染 bug）：
    // 快照文件名按 room 资源索引命名（room_<idx>.json），目录跨章共享，
    // 所以 ch1/ch2 跑过之后留下的快照会在 ch4/ch5 遍历时被误应用。
    // 更致命的是旧代码在这里无条件 global.chapter = 快照的章号 ⇒ 之后新房间
    // 里对象的 Create 走错章分支（实测 obj_mainchara 的 tower_shake_xoffset 只在
    // if (global.chapter == 4) 里赋值 ⇒ ch4 全章 Code Error）。
    // 章号不一致直接拒绝应用（等于裸 warp，由调用方决定是否继续）。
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
    // flag 全表（长度不一致时只填交集，不重建数组）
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
    // 队伍血量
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
    // 角色槽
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
    // 武器 / 护甲 / 道具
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

// ---- 完整恢复：剧情量 + 房间 + 玩家坐标（用户 2026-11-18 要的「游戏状态快照」）----
// 与 load 的差别：load 只覆盖剧情量、停在原地，得自己再 warp；restore 一步回到
// 「某房间 + 某坐标 + 当时的 plot/flags/队伍」，重启游戏后也能直接接上，
// 不用重走「章节选择 → 造身体 → 名字 → 开场对白」。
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
    // 先应用剧情量（load 内部会做章一致性校验，不一致直接 -1 退出，不动房间）
    var _ap = ntl_snap("load", _tagR);
    if (_ap <= 0) return -1;
    // 玩家落点：等房间实例创建完再摆（见下面的 tick pending）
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

// ---- 按房间号应用（warp 用）：有快照就应用，返回 1/0 ----
if (_op == "applyroom")
{
    if (string_trim(_arg) == "") return 0;
    var _rid = real(_arg);
    var _rpath = _snapRoot + "room_" + string(_rid) + ".json";
    if (!file_exists(_rpath)) return 0;
    var _r = ntl_snap("load", "room_" + string(_rid));
    return (_r > 0) ? 1 : 0;
}

// ---- 列出已有快照 ----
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

// ---- 自动采集开关 ----
if (_op == "auto")
{
    var _a = string_lower(string_trim(_arg));
    if (_a == "off" || _a == "0") global.ntl_snap_auto = 0;
    else global.ntl_snap_auto = 1;
    return global.ntl_snap_auto;
}
if (_op == "status") return global.ntl_snap_auto;

// ---------- tick：每帧（由 ntl_console_power_tick 调）----------
if (_op != "tick") return 0;

// restore 之后把玩家摆回快照坐标：必须等房间实例创建完（room_goto 当帧还没有
// obj_mainchara），且要躲开房间 Create 里对玩家坐标的初始化，所以等 3 帧。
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
