namespace NtlMapEdit;

/// <summary>
/// GML runtime for the light-world battle MVP. Every entry becomes gml/&lt;name&gt;.gml, one function per file
/// (the injector requires the file name to equal the function name). The runtime is deliberately independent
/// of the dark-world battle objects: it never creates obj_battlecontroller / obj_encounterbasic / obj_battleback,
/// never sets global.darkzone, and never calls scr_endcombat.
/// </summary>
public static class LightBattleRuntimeTemplates
{
    public static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase);

    static LightBattleRuntimeTemplates()
    {
        Files["ntllb_get"] = """
function ntllb_get(_s, _k)
{
    if (is_struct(_s) && variable_struct_exists(_s, _k)) return variable_struct_get(_s, _k);
    return undefined;
}
""";

        Files["ntllb_num"] = """
function ntllb_num(_s, _k, _d)
{
    var _v = ntllb_get(_s, _k);
    if (is_real(_v)) return _v;
    return _d;
}
""";

        Files["ntllb_str"] = """
function ntllb_str(_s, _k, _d)
{
    var _v = ntllb_get(_s, _k);
    if (is_string(_v)) return _v;
    return _d;
}
""";

        Files["ntllb_bool"] = """
function ntllb_bool(_s, _k, _d)
{
    var _v = ntllb_get(_s, _k);
    if (is_bool(_v)) return _v;
    if (is_real(_v)) return _v != 0;
    return _d;
}
""";

        Files["ntllb_arr"] = """
function ntllb_arr(_s, _k)
{
    var _v = ntllb_get(_s, _k);
    if (is_array(_v)) return _v;
    return [];
}
""";

        Files["ntllb_flag"] = """
function ntllb_flag(_i)
{
    if (!variable_global_exists("flag")) return 0;
    var _f = global.flag;
    if (!is_array(_f)) return 0;
    var _n = floor(_i);
    if (_n < 0 || _n >= array_length(_f)) return 0;
    var _v = _f[_n];
    if (is_real(_v)) return _v;
    if (is_bool(_v)) { if (_v) return 1; return 0; }
    return 0;
}
""";

        Files["ntllb_once_seen"] = """
function ntllb_once_seen(_key, _persist)
{
    if (!variable_global_exists("ntllb_once")) return false;
    if (!is_real(global.ntllb_once)) return false;
    return ds_map_exists(global.ntllb_once, _key);
}
""";

        Files["ntllb_once_mark"] = """
function ntllb_once_mark(_key, _persist)
{
    if (!variable_global_exists("ntllb_once") || !is_real(global.ntllb_once)) global.ntllb_once = ds_map_create();
    if (!ds_map_exists(global.ntllb_once, _key)) ds_map_add(global.ntllb_once, _key, 1);
    return 1;
}
""";

        Files["ntllb_find"] = """
function ntllb_find(_key)
{
    var _es = ntllb_arr(global.ntllb_cfg, "encounters");
    var _n = array_length(_es);
    if (is_real(_key)) {
        var _i = floor(_key);
        if (_i >= 0 && _i < _n) return _es[_i];
        return undefined;
    }
    var _s = string(_key);
    for (var _i = 0; _i < _n; _i += 1) {
        if (ntllb_str(_es[_i], "id", "") == _s) return _es[_i];
    }
    return undefined;
}
""";


        Files["ntllb_enemy_def"] = """
function ntllb_enemy_def(_encounter)
{
    var _en = ntllb_get(_encounter, "enemy");
    if (is_struct(_en)) return _en;
    if (!is_string(_en) || _en == "") return undefined;
    var _list = ntllb_arr(global.ntllb_cfg, "enemies");
    for (var _i = 0; _i < array_length(_list); _i += 1) {
        if (ntllb_str(_list[_i], "id", "") == _en) return _list[_i];
    }
    return undefined;
}
""";

        Files["ntllb_attack_def"] = """
function ntllb_attack_def(_encounter, _turn)
{
    var _ref = ntllb_get(_turn, "attack");
    if (is_struct(_ref)) return _ref;
    if (!is_string(_ref) || _ref == "") return undefined;
    var _list = ntllb_arr(global.ntllb_cfg, "attacks");
    for (var _i = 0; _i < array_length(_list); _i += 1) {
        if (ntllb_str(_list[_i], "id", "") == _ref) return _list[_i];
    }
    return undefined;
}
""";

        Files["ntllb_condition_ok"] = """
function ntllb_condition_ok(_tr)
{
    var _c = ntllb_str(_tr, "condition", "");
    if (_c == "") return true;
    var _rest = _c;
    while (string_length(_rest) > 0) {
        var _p = string_pos(";", _rest);
        var _tok = (_p > 0) ? string_copy(_rest, 1, _p - 1) : _rest;
        if (_p > 0) _rest = string_delete(_rest, 1, _p); else _rest = "";
        _tok = string_trim(_tok);
        if (_tok == "") continue;
        if (string_pos("flag:", _tok) == 1) {
            if (ntllb_flag(real(string_delete(_tok, 1, 5))) <= 0) return false;
        } else if (string_pos("notflag:", _tok) == 1) {
            if (ntllb_flag(real(string_delete(_tok, 1, 8))) > 0) return false;
        } else if (string_pos("room:", _tok) == 1) {
            if (string_delete(_tok, 1, 5) != string(room_get_name(room))) return false;
        } else if (string_pos("hp_below:", _tok) == 1) {
            var _gmh = 20;
            if (variable_global_exists("maxhp") && is_array(global.maxhp) && array_length(global.maxhp) > 0) _gmh = max(1, global.maxhp[0]);
            var _ghp = _gmh;
            if (variable_global_exists("hp") && is_array(global.hp) && array_length(global.hp) > 0) _ghp = global.hp[0];
            if (100 * _ghp / _gmh >= real(string_delete(_tok, 1, 10))) return false;
        } else if (string_pos("hp_at_least:", _tok) == 1) {
            var _gmh2 = 20;
            if (variable_global_exists("maxhp") && is_array(global.maxhp) && array_length(global.maxhp) > 0) _gmh2 = max(1, global.maxhp[0]);
            var _ghp2 = _gmh2;
            if (variable_global_exists("hp") && is_array(global.hp) && array_length(global.hp) > 0) _ghp2 = global.hp[0];
            if (100 * _ghp2 / _gmh2 < real(string_delete(_tok, 1, 13))) return false;
        } else {
            return false;
        }
    }
    return true;
}
""";

        Files["ntllb_register"] = """
function ntllb_register(_bucket, _json)
{
    if (!is_string(_json) || _json == "") return 0;
    var _v = json_parse(_json);
    if (!is_struct(_v)) return 0;
    var _id = ntllb_str(_v, "id", "");
    if (_id == "") return 0;
    var _list = ntllb_arr(global.ntllb_cfg, _bucket);
    for (var _i = 0; _i < array_length(_list); _i += 1) {
        if (ntllb_str(_list[_i], "id", "") == _id) {
            _list[_i] = _v;
            variable_struct_set(global.ntllb_cfg, _bucket, _list);
            return 1;
        }
    }
    array_push(_list, _v);
    variable_struct_set(global.ntllb_cfg, _bucket, _list);
    return 1;
}
""";

        Files["ntllb_register_enemy"] = """
function ntllb_register_enemy(_json)
{
    return ntllb_register("enemies", _json);
}
""";

        Files["ntllb_register_attack"] = """
function ntllb_register_attack(_json)
{
    return ntllb_register("attacks", _json);
}
""";

        Files["ntllb_on"] = """
function ntllb_on(_event, _cb)
{
    if (_event == "" || !is_method(_cb)) return false;
    if (!variable_global_exists("ntllb_callbacks") || !is_real(global.ntllb_callbacks)) global.ntllb_callbacks = ds_map_create();
    var _a = ds_map_find_value(global.ntllb_callbacks, _event);
    if (!is_array(_a)) _a = [];
    array_push(_a, _cb);
    ds_map_replace(global.ntllb_callbacks, _event, _a);
    return true;
}
""";

        Files["ntllb_emit"] = """
function ntllb_emit(_event, _payload)
{
    if (!variable_global_exists("ntllb_callbacks") || !is_real(global.ntllb_callbacks)) return 0;
    var _a = ds_map_find_value(global.ntllb_callbacks, _event);
    if (!is_array(_a)) return 0;
    var _n = 0;
    for (var _i = 0; _i < array_length(_a); _i += 1) {
        if (!is_method(_a[_i])) continue;
        var _m = _a[_i];
        _m(_payload);
        _n += 1;
    }
    return _n;
}
""";

        Files["ntllb_state"] = """
function ntllb_state()
{
    var _c = instance_find(ntllb_controller, 0);
    if (global.ntllb_active != 1 || !instance_exists(_c)) {
        return { active: false, lastResult: global.ntllb_last_result };
    }
    return {
        active: true,
        phase: _c.phase,
        encounterId: ntllb_str(_c.encounter, "id", ""),
        playerHp: _c.playerHp,
        playerMaxHp: _c.playerMaxHp,
        enemyHp: _c.enemyHp,
        enemyMercy: _c.enemyMercy,
        turn: _c.turnIndex,
        lastResult: global.ntllb_last_result
    };
}
""";

        Files["ntllb_stop"] = """
function ntllb_stop(_result)
{
    if (global.ntllb_active != 1) return 0;
    with (ntllb_controller) ntllb_finish(clamp(_result, 0, 3));
    return 1;
}
""";

        Files["ntllb_api_init"] = """
function ntllb_api_init()
{
    global.LightBattle = {
        start: function(_id) { return ntllb_start(_id); },
        end: function(_result) { return ntllb_stop(_result); },
        is_active: function() { return global.ntllb_active == 1; },
        get_state: function() { return ntllb_state(); },
        on: function(_event, _cb) { return ntllb_on(_event, _cb); },
        register_enemy: function(_json) { return ntllb_register_enemy(_json); },
        register_attack: function(_json) { return ntllb_register_attack(_json); }
    };
    return 1;
}
""";

        Files["ntllb_apply_turn"] = """
function ntllb_apply_turn(_c)
{
    var _turns = ntllb_arr(_c.encounter, "turns");
    var _turn = undefined;
    if (array_length(_turns) > 0) _turn = _turns[clamp(_c.turnIndex, 0, array_length(_turns) - 1)];
    var _atk = ntllb_attack_def(_c.encounter, _turn);
    _c.attackScript = ntllb_str(_atk, "script", ntllb_str(_turn, "script", ""));
    _c.soulDuration = max(30, ntllb_num(_atk, "soulDuration", ntllb_num(_turn, "soulDuration", ntllb_num(_c.encounter, "soulDuration", 240))));
    _c.bulletEvery = max(5, ntllb_num(_atk, "bulletEvery", ntllb_num(_turn, "bulletEvery", ntllb_num(_c.encounter, "bulletEvery", 30))));
    _c.bulletCount = max(1, ntllb_num(_atk, "bulletCount", ntllb_num(_turn, "bulletCount", ntllb_num(_c.encounter, "bulletCount", 2))));
    _c.bulletSpeed = max(1, ntllb_num(_atk, "bulletSpeed", ntllb_num(_turn, "bulletSpeed", ntllb_num(_c.encounter, "bulletSpeed", 3))));
    _c.bulletDamage = max(1, ntllb_num(_atk, "bulletDamage", ntllb_num(_turn, "bulletDamage", ntllb_num(_c.encounter, "bulletDamage", max(1, _c.enemyAt - _c.playerDefense)))));
    _c.bulletPattern = ntllb_str(_atk, "pattern", ntllb_str(_turn, "pattern", ntllb_str(_c.encounter, "bulletPattern", "rain")));
    _c.attackWaves = ntllb_arr(_atk, "waves");
    if (array_length(_c.attackWaves) <= 0) _c.attackWaves = ntllb_arr(_turn, "waves");
    _c.waveIndex = 0;
    return 1;
}
""";

        Files["ntllb_turn_msg"] = """
function ntllb_turn_msg(_encounter, _index)
{
    var _turns = ntllb_arr(_encounter, "turns");
    if (array_length(_turns) <= 0) return "* The enemy blocks the way.";
    var _i = clamp(_index, 0, array_length(_turns) - 1);
    return ntllb_str(_turns[_i], "message", "* The enemy blocks the way.");
}
""";



        Files["ntllb_soul_apply_mode"] = """
function ntllb_soul_apply_mode(_s)
{
    // Future soul modes (blue/yellow/...) plug in here. Unknown modes fall back to red.
    var _mode = _s.mode;
    if (_mode != "red") _mode = "red";
    _s.mode = _mode;
    _s.radius = _s.owner.soulRadius;
    _s.speed = _s.owner.soulSpeed;
    return _mode;
}
""";

        Files["ntllb_soul_create"] = """
function ntllb_soul_create()
{
    owner = noone;
    mode = "red";
    radius = 6;
    speed = 3;
    inv = 0;
    boxX = 0;
    boxY = 0;
    boxW = 0;
    boxH = 0;
    depth = -9999;
}
""";

        Files["ntllb_soul_step"] = """
function ntllb_soul_step()
{
    if (!instance_exists(owner)) { instance_destroy(); exit; }
    if (owner.phase != "soul") { instance_destroy(); exit; }

    var _dx = keyboard_check(vk_right) - keyboard_check(vk_left);
    var _dy = keyboard_check(vk_down) - keyboard_check(vk_up);
    if (_dx != 0 && _dy != 0) {
        _dx *= 0.7071;
        _dy *= 0.7071;
    }
    x = clamp(x + _dx * speed, boxX + radius, boxX + boxW - radius);
    y = clamp(y + _dy * speed, boxY + radius, boxY + boxH - radius);

    if (inv > 0) inv -= 1;
    if (inv <= 0) {
        var _bo = asset_get_index("ntllb_bullet");
        if (_bo < 0) exit;
        var _n = instance_number(_bo);
        for (var _i = _n - 1; _i >= 0; _i -= 1) {
            var _b = instance_find(_bo, _i);
            if (!instance_exists(_b)) continue;
            if (_b.owner != owner) continue;
            if (point_distance(x, y, _b.x, _b.y) > radius + _b.radius) continue;
            owner.playerHp = max(0, owner.playerHp - _b.damage);
            with (_b) instance_destroy();
            inv = owner.soulInv;
            if (owner.playerHp <= 0) {
                owner.message = ntllb_str(owner.encounter, "defeatMessage", "* You lost...");
                owner.phase = "defeat";
                owner.phaseFrames = 0;
                instance_destroy();
                exit;
            }
            break;
        }
    }
}
""";

        Files["ntllb_soul_draw"] = """
function ntllb_soul_draw()
{
    if (!instance_exists(owner)) exit;
    if (inv > 0 && (inv div 4) mod 2 == 0) exit;
    draw_set_color(c_red);
    draw_circle(x - 3, y - 3, 4, false);
    draw_circle(x + 3, y - 3, 4, false);
    draw_triangle(x - 7, y - 2, x + 7, y - 2, x, y + 7, false);
    draw_set_color(c_white);
}
""";

        Files["ntllb_bullet_create"] = """
function ntllb_bullet_create()
{
    owner = noone;
    vx = 0;
    vy = 0;
    radius = 6;
    damage = 1;
    life = 300;
    tint = make_color_rgb(240, 220, 160);
    spr = "";
    depth = -9998;
}
""";

        Files["ntllb_bullet_step"] = """
function ntllb_bullet_step()
{
    if (!instance_exists(owner)) { instance_destroy(); exit; }
    x += vx;
    y += vy;
    life -= 1;
    if (life <= 0) { instance_destroy(); exit; }
    if (x < owner.boxX - 160 || x > owner.boxX + owner.boxW + 160
        || y < owner.boxY - 160 || y > owner.boxY + owner.boxH + 80) instance_destroy();
}
""";

        Files["ntllb_bullet_draw"] = """
function ntllb_bullet_draw()
{
    if (spr != "") {
        var _si = asset_get_index(spr);
        if (_si >= 0) { draw_sprite_ext(_si, 0, x, y, 1, 1, 0, c_white, 1); exit; }
    }
    draw_set_color(tint);
    draw_circle(x, y, radius, false);
    draw_set_color(c_white);
}
""";

        Files["ntllb_bullet_wave"] = """
function ntllb_bullet_wave(_wave)
{
    var _c = instance_find(ntllb_controller, 0);
    if (!instance_exists(_c)) return 0;
    var _bo = asset_get_index("ntllb_bullet");
    if (_bo < 0) return 0;
    var _pat = is_struct(_wave) ? ntllb_str(_wave, "pattern", _c.bulletPattern) : _c.bulletPattern;
    var _speed = is_struct(_wave) ? max(1, ntllb_num(_wave, "speed", _c.bulletSpeed)) : _c.bulletSpeed;
    var _dmg = is_struct(_wave) ? max(1, ntllb_num(_wave, "damage", _c.bulletDamage)) : _c.bulletDamage;
    var _spr = is_struct(_wave) ? ntllb_str(_wave, "sprite", "") : "";
    var _n = max(1, is_struct(_wave) ? ntllb_num(_wave, "count", _c.bulletCount) : _c.bulletCount);
    for (var _i = 0; _i < _n; _i += 1) {
        var _b = instance_create(_c.boxX + random(_c.boxW), _c.boxY - 24, _bo);
        _b.owner = _c;
        _b.radius = 6;
        _b.damage = _dmg;
        _b.life = 300;
        _b.spr = _spr;
        if (_pat == "side") {
            _b.x = _c.boxX + _c.boxW + 24;
            _b.y = _c.boxY + random(_c.boxH);
            _b.vx = -_speed;
            _b.vy = 0;
        } else {
            _b.vx = 0;
            _b.vy = _speed;
        }
    }
    return _n;
}
""";

        Files["ntllb_attack_start"] = """
function ntllb_attack_start()
{
    var _c = instance_find(ntllb_controller, 0);
    if (!instance_exists(_c)) return 0;
    var _so = asset_get_index("ntllb_soul");
    if (_so < 0) return 0;
    var _s = instance_create(_c.boxX + _c.boxW / 2, _c.boxY + _c.boxH / 2, _so);
    _s.owner = _c;
    _s.boxX = _c.boxX;
    _s.boxY = _c.boxY;
    _s.boxW = _c.boxW;
    _s.boxH = _c.boxH;
    ntllb_soul_apply_mode(_s);
    if (_c.attackScript != "") {
        var _sc = asset_get_index(_c.attackScript);
        if (_sc >= 0) script_execute(_sc, _c);
    }
    return _s;
}
""";

        Files["ntllb_attack_end"] = """
function ntllb_attack_end()
{
    var _so = asset_get_index("ntllb_soul");
    if (_so >= 0) with (_so) instance_destroy();
    var _bo = asset_get_index("ntllb_bullet");
    if (_bo >= 0) with (_bo) instance_destroy();
}
""";

        Files["ntllb_has_tag"] = """
function ntllb_has_tag(_hay, _needle)
{
    var _h = string_lower(string(_hay));
    var _n = string_lower(string(_needle));
    if (_n == "") return false;
    return string_pos(_n, _h) > 0;
}
""";

        Files["ntllb_act_available"] = """
function ntllb_act_available(_act, _mercy, _hp, _maxhp, _turn, _state)
{
    var _c = ntllb_str(_act, "condition", "always");
    if (_c == "" || _c == "always") return true;
    if (string_pos("mercy_at_least:", _c) == 1) {
        return _mercy >= real(string_delete(_c, 1, string_length("mercy_at_least:")));
    }
    if (string_pos("hp_below:", _c) == 1) {
        var _pct = 100 * _hp / max(1, _maxhp);
        return _pct < real(string_delete(_c, 1, string_length("hp_below:")));
    }
    if (string_pos("turn_at_least:", _c) == 1) {
        return _turn >= real(string_delete(_c, 1, string_length("turn_at_least:")));
    }
    if (string_pos("flag:", _c) == 1) {
        return ntllb_flag(real(string_delete(_c, 1, string_length("flag:")))) != 0;
    }
    if (string_pos("state:", _c) == 1) {
        return _state == string_delete(_c, 1, string_length("state:"));
    }
    return false;
}
""";

        Files["ntllb_item_list"] = """
function ntllb_item_list(_encounter)
{
    if (!variable_global_exists("ntllb_items") || !is_real(global.ntllb_items)) global.ntllb_items = ds_map_create();
    var _src = ntllb_arr(_encounter, "items");
    var _out = [];
    for (var _i = 0; _i < array_length(_src); _i += 1) {
        var _it = _src[_i];
        var _id = ntllb_str(_it, "id", "");
        if (_id == "") continue;
        if (!ds_map_exists(global.ntllb_items, _id)) ds_map_add(global.ntllb_items, _id, max(0, ntllb_num(_it, "count", 1)));
        var _n = ds_map_find_value(global.ntllb_items, _id);
        if (is_real(_n) && _n > 0) array_push(_out, _it);
    }
    return _out;
}
""";

        Files["ntllb_item_take"] = """
function ntllb_item_take(_item)
{
    if (!variable_global_exists("ntllb_items") || !is_real(global.ntllb_items)) return 0;
    var _id = ntllb_str(_item, "id", "");
    if (_id == "" || !ds_map_exists(global.ntllb_items, _id)) return 0;
    var _n = ds_map_find_value(global.ntllb_items, _id);
    if (!is_real(_n) || _n <= 0) return 0;
    ds_map_replace(global.ntllb_items, _id, _n - 1);
    return 1;
}
""";

        Files["ntllb_result_name"] = """
function ntllb_result_name(_r)
{
    if (_r == 1) return "victory";
    if (_r == 2) return "fled";
    if (_r == 3) return "spared";
    return "defeat";
}
""";

        Files["ntllb_init"] = """
function ntllb_init(_json)
{
    global.ntllb_cfg = json_parse(_json);
    global.ntllb_active = 0;
    global.ntllb_pending = undefined;
    global.ntllb_saved = undefined;
    global.ntllb_last_result = -1;
    global.ntllb_cooldown = 0;
    if (!variable_global_exists("ntllb_once")) global.ntllb_once = ds_map_create();
    if (!variable_global_exists("ntllb_callbacks")) global.ntllb_callbacks = ds_map_create();
    ntllb_api_init();
    ntl_hook("on_frame", ntllb_frame);
    ntl_console_register("lightbattle", "Light-world battle MVP: list / start / stop / info", ntllb_cmd, "lightbattle list|start <id>|stop|info", "action");
    var _es = ntllb_arr(global.ntllb_cfg, "encounters");
    ntl_log("ntllb", "[lightbattle] loaded " + string(array_length(_es)) + " encounter(s) (console: lightbattle list)");
    return array_length(_es);
}
""";

        Files["ntllb_frame"] = """
function ntllb_frame(_args)
{
    if (global.ntllb_cooldown > 0) global.ntllb_cooldown -= 1;
    if (global.ntllb_active == 1) return 0;
    return ntllb_trigger_check();
}
""";

        Files["ntllb_trigger_check"] = """
function ntllb_trigger_check()
{
    if (variable_global_exists("darkzone") && global.darkzone == 1) return 0;
    if (global.ntllb_cooldown > 0) return 0;
    var _es = ntllb_arr(global.ntllb_cfg, "encounters");
    var _n = array_length(_es);
    if (_n <= 0) return 0;
    var _mc = instance_find(obj_mainchara, 0);
    if (!instance_exists(_mc)) return 0;
    var _rm = string(room_get_name(room));
    var _px = _mc.x;
    var _py = _mc.y;
    for (var _i = 0; _i < _n; _i += 1) {
        var _e = _es[_i];
        if (!ntllb_bool(_e, "enabled", true)) continue;
        var _tr = ntllb_get(_e, "trigger");
        if (!is_struct(_tr)) continue;
        var _room = ntllb_str(_tr, "room", "");
        if (_room != "" && _room != _rm) continue;
        var _rf = ntllb_num(_tr, "requiredFlag", 0);
        if (_rf > 0 && ntllb_flag(_rf) == 0) continue;
        if (!ntllb_condition_ok(_tr)) continue;
        var _r = ntllb_num(_tr, "radius", 64);
        var _tx = ntllb_num(_tr, "x", _px);
        var _ty = ntllb_num(_tr, "y", _py);
        if (_r > 0 && point_distance(_px, _py, _tx, _ty) > _r) continue;
        var _mode = ntllb_str(_tr, "mode", "interact");
        if (_mode != "auto") {
            if (!button1_p()) continue;
        }
        var _id = ntllb_str(_e, "id", "");
        var _key = "lightbattle:" + _id;
        var _once = ntllb_bool(_tr, "once", true);
        if (_once && ntllb_once_seen(_key, false)) continue;
        var _started = ntllb_start(_id);
        if (_started == 1 && _once) ntllb_once_mark(_key, false);
        return _started;
    }
    return 0;
}
""";

        Files["ntllb_start"] = """
function ntllb_start(_id)
{
    if (global.ntllb_active == 1) {
        ntl_log("ntllb", "[lightbattle] already active; ignoring start " + string(_id));
        return 0;
    }
    if (global.ntllb_cooldown > 0) {
        ntl_log("ntllb", "[lightbattle] cooldown; ignoring start " + string(_id));
        return 0;
    }
    if (variable_global_exists("darkzone") && global.darkzone == 1) {
        ntl_log("ntllb", "[lightbattle] refused: the dark world keeps the vanilla battle system");
        return 0;
    }
    var _e = ntllb_find(_id);
    if (!is_struct(_e)) {
        ntl_log("ntllb", "[lightbattle] encounter not found: " + string(_id));
        return 0;
    }
    var _mc = instance_find(obj_mainchara, 0);
    if (!instance_exists(_mc)) {
        ntl_log("ntllb", "[lightbattle] refused: obj_mainchara is not in the room");
        return 0;
    }
    var _o = asset_get_index("ntllb_controller");
    if (_o < 0) {
        ntl_log("ntllb", "[lightbattle] refused: ntllb_controller object is missing from the mod");
        return 0;
    }
    global.ntllb_saved = {
        player: _mc,
        x: _mc.x,
        y: _mc.y,
        visible: _mc.visible,
        interact: (variable_global_exists("interact") ? global.interact : 0)
    };
    global.ntllb_pending = _e;
    global.ntllb_active = 1;
    _mc.visible = 0;
    global.interact = 1;
    instance_create(0, 0, _o);
    ntl_log("ntllb", "[lightbattle] start " + ntllb_str(_e, "id", "?") + " (" + ntllb_str(_e, "name", "") + ")");
    ntllb_emit("start", { id: ntllb_str(_e, "id", "") });
    return 1;
}
""";

        Files["ntllb_controller_create"] = """
function ntllb_controller_create()
{
    encounter = global.ntllb_pending;
    if (!is_struct(encounter)) { instance_destroy(); exit; }
    phase = "intro";
    phaseFrames = 0;
    selected = 0;
    turnIndex = 0;
    fightPos = 0;
    fightDir = 1;
    playerName = ntllb_str(encounter, "playerName", "KRIS");
    playerLv = ntllb_num(encounter, "lv", 1);
    var _ghp = 20;
    if (variable_global_exists("hp") && is_array(global.hp) && array_length(global.hp) > 0 && is_real(global.hp[0])) _ghp = global.hp[0];
    playerHp = max(1, ntllb_num(encounter, "hp", _ghp));
    var _gmh = max(playerHp, 20);
    if (variable_global_exists("maxhp") && is_array(global.maxhp) && array_length(global.maxhp) > 0 && is_real(global.maxhp[0])) _gmh = global.maxhp[0];
    playerMaxHp = max(playerHp, ntllb_num(encounter, "maxHp", _gmh));
    var _en = ntllb_enemy_def(encounter);
    enemyName = is_struct(_en) ? ntllb_str(_en, "name", ntllb_str(encounter, "enemyName", "ENEMY")) : ntllb_str(encounter, "enemyName", "ENEMY");
    enemySprite = is_struct(_en) ? ntllb_str(_en, "sprite", ntllb_str(encounter, "enemySprite", "spr_dummymonster")) : ntllb_str(encounter, "enemySprite", "spr_dummymonster");
    enemyHp = max(1, is_struct(_en) ? ntllb_num(_en, "hp", ntllb_num(encounter, "enemyHp", 30)) : ntllb_num(encounter, "enemyHp", 30));
    enemyMaxHp = enemyHp;
    enemyAt = is_struct(_en) ? ntllb_num(_en, "at", ntllb_num(encounter, "enemyAt", 4)) : ntllb_num(encounter, "enemyAt", 4);
    enemyDf = is_struct(_en) ? ntllb_num(_en, "df", ntllb_num(encounter, "enemyDf", 0)) : ntllb_num(encounter, "enemyDf", 0);
    enemyMercy = 0;
    enemyMercyMax = max(1, is_struct(_en) ? ntllb_num(_en, "mercyMax", ntllb_num(encounter, "mercyMax", 100)) : ntllb_num(encounter, "mercyMax", 100));
    enemyState = is_struct(_en) ? ntllb_str(_en, "state", ntllb_str(encounter, "enemyState", "")) : ntllb_str(encounter, "enemyState", "");
    enemyWeakness = string_lower(is_struct(_en) ? ntllb_str(_en, "weakness", ntllb_str(encounter, "enemyWeakness", "")) : ntllb_str(encounter, "enemyWeakness", ""));
    enemyResist = string_lower(is_struct(_en) ? ntllb_str(_en, "resist", ntllb_str(encounter, "enemyResist", "")) : ntllb_str(encounter, "enemyResist", ""));
    enemyNonLethal = is_struct(_en) ? ntllb_bool(_en, "nonLethal", ntllb_bool(encounter, "enemyNonLethal", false)) : ntllb_bool(encounter, "enemyNonLethal", false);
    enemyIntro = is_struct(_en) ? ntllb_str(_en, "intro", "") : "";
    enemyDefeatText = is_struct(_en) ? ntllb_str(_en, "defeatText", "") : "";
    playerAttack = ntllb_num(encounter, "playerAttack", 5);
    playerDefense = ntllb_num(encounter, "playerDefense", 0);
    fleeLocked = ntllb_bool(encounter, "fleeLocked", false);
    specialEnd = is_struct(_en) ? ntllb_str(_en, "spareText", ntllb_str(encounter, "specialEnd", "")) : ntllb_str(encounter, "specialEnd", "");
    acts = is_struct(_en) ? ntllb_arr(_en, "acts") : [];
    if (array_length(acts) <= 0) acts = ntllb_arr(encounter, "acts");
    actIndex = 0;
    items = [];
    itemIndex = 0;
    mercyIndex = 0;
    targetIndex = 0;
    targetName = enemyName;
    lastJudge = "";
    lastResult = -1;
    commands = ["FIGHT", "ACT", "ITEM", "MERCY"];
    soulMode = ntllb_str(encounter, "soulMode", "red");
    soulSpeed = max(1, ntllb_num(encounter, "soulSpeed", 3.5));
    soulRadius = max(3, ntllb_num(encounter, "soulRadius", 6));
    soulInv = max(1, ntllb_num(encounter, "soulInv", 45));
    soulDuration = max(30, ntllb_num(encounter, "soulDuration", 240));
    bulletEvery = max(5, ntllb_num(encounter, "bulletEvery", 30));
    bulletCount = max(1, ntllb_num(encounter, "bulletCount", 2));
    bulletSpeed = max(1, ntllb_num(encounter, "bulletSpeed", 3));
    bulletDamage = max(1, ntllb_num(encounter, "bulletDamage", max(1, enemyAt - playerDefense)));
    bulletPattern = ntllb_str(encounter, "bulletPattern", "rain");

    var _vx = 0;
    var _vy = 0;
    var _vw = room_width;
    var _vh = room_height;
    if (view_enabled) {
        _vx = camera_get_view_x(view_camera[0]);
        _vy = camera_get_view_y(view_camera[0]);
        _vw = camera_get_view_width(view_camera[0]);
        _vh = camera_get_view_height(view_camera[0]);
    }
    boxW = min(460, _vw - 120);
    boxH = min(180, _vh - 240);
    boxX = _vx + (_vw - boxW) / 2;
    boxY = _vy + 110;

    ntllb_apply_turn(id);
    message = (enemyIntro != "") ? enemyIntro : ntllb_turn_msg(encounter, 0);
    depth = -10000;
}
""";

        Files["ntllb_controller_step"] = """
function ntllb_controller_step()
{
    if (global.ntllb_active != 1) { instance_destroy(); exit; }
    phaseFrames += 1;

    if (phase == "intro") {
        if (phaseFrames >= 45) {
            phase = "command";
            phaseFrames = 0;
            ntllb_apply_turn(id);
            message = (enemyIntro != "") ? enemyIntro : ntllb_turn_msg(encounter, turnIndex);
        }
        exit;
    }

    if (phase == "command") {
        if (keyboard_check_pressed(vk_left)) selected = (selected + 3) mod 4;
        if (keyboard_check_pressed(vk_right)) selected = (selected + 1) mod 4;
        if (!button1_p()) exit;
        if (selected == 0) {
            targetIndex = 0;
            targetName = enemyName;
            phase = "target";
            phaseFrames = 0;
            message = "* Choose a target.";
        } else if (selected == 1) {
            acts = ntllb_arr(encounter, "acts");
            if (array_length(acts) <= 0) {
                message = "* Nothing to ACT right now.";
                phase = "result";
                phaseFrames = 0;
            } else {
                actIndex = 0;
                phase = "actmenu";
                phaseFrames = 0;
                message = "* Choose an ACT.";
            }
        } else if (selected == 2) {
            items = ntllb_item_list(encounter);
            if (array_length(items) <= 0) {
                message = "* No items available.";
                phase = "result";
                phaseFrames = 0;
            } else {
                itemIndex = 0;
                phase = "itemmenu";
                phaseFrames = 0;
                message = "* Choose an item.";
            }
        } else {
            mercyIndex = 0;
            phase = "mercymenu";
            phaseFrames = 0;
            message = "* SPARE or FLEE.";
        }
        exit;
    }

    if (phase == "target") {
        if (keyboard_check_pressed(vk_left) || keyboard_check_pressed(vk_right)) {
            targetIndex = 0;
            targetName = enemyName;
        }
        if (!button1_p()) exit;
        phase = "fight";
        phaseFrames = 0;
        fightPos = 0;
        fightDir = 1;
        message = "* " + targetName + ": press Z inside the bar.";
        exit;
    }

    if (phase == "actmenu") {
        if (keyboard_check_pressed(vk_left)) actIndex = (actIndex + array_length(acts) - 1) mod array_length(acts);
        if (keyboard_check_pressed(vk_right)) actIndex = (actIndex + 1) mod array_length(acts);
        if (!button1_p()) exit;
        var _act = acts[actIndex];
        if (ntllb_act_available(_act, enemyMercy, playerHp, playerMaxHp, turnIndex, enemyState)) {
            enemyMercy = min(enemyMercyMax, enemyMercy + ntllb_num(_act, "mercy", 0));
            var _st = ntllb_str(_act, "state", "");
            if (_st != "") enemyState = _st;
            var _sf = ntllb_num(_act, "setFlag", 0);
            if (_sf > 0 && variable_global_exists("flag") && is_array(global.flag) && _sf < array_length(global.flag)) global.flag[_sf] = 1;
            message = ntllb_str(_act, "text", "* It reacts.");
        } else {
            message = ntllb_str(_act, "failText", "* That does not work yet.");
        }
        phase = "result";
        phaseFrames = 0;
        exit;
    }

    if (phase == "itemmenu") {
        if (keyboard_check_pressed(vk_left)) itemIndex = (itemIndex + array_length(items) - 1) mod array_length(items);
        if (keyboard_check_pressed(vk_right)) itemIndex = (itemIndex + 1) mod array_length(items);
        if (!button1_p()) exit;
        var _item = items[itemIndex];
        var _heal = ntllb_num(_item, "heal", 10);
        playerHp = min(playerMaxHp, playerHp + _heal);
        ntllb_item_take(_item);
        message = "* " + ntllb_str(_item, "name", "ITEM") + " restored " + string(_heal) + " HP.";
        phase = "result";
        phaseFrames = 0;
        exit;
    }

    if (phase == "mercymenu") {
        if (keyboard_check_pressed(vk_left)) mercyIndex = (mercyIndex + 1) mod 2;
        if (keyboard_check_pressed(vk_right)) mercyIndex = (mercyIndex + 1) mod 2;
        if (!button1_p()) exit;
        if (mercyIndex == 0) {
            if (enemyMercy >= enemyMercyMax) {
                message = ntllb_str(encounter, "specialEnd", ntllb_str(encounter, "victoryMessage", "* You spared it."));
                phase = "victory";
                phaseFrames = 0;
                lastResult = 3;
            } else {
                message = "* You can't spare this enemy yet.";
                phase = "result";
                phaseFrames = 0;
            }
        } else {
            if (fleeLocked) {
                message = ntllb_str(encounter, "fleeLockedMessage", "* The story won't let you flee.");
                phase = "result";
                phaseFrames = 0;
            } else {
                lastResult = 2;
                ntllb_finish(2);
            }
        }
        exit;
    }

    if (phase == "fight") {
        fightPos += fightDir * 4;
        if (fightPos >= 100) { fightPos = 100; fightDir = -1; }
        if (fightPos <= 0) { fightPos = 0; fightDir = 1; }
        if (!button1_p()) exit;
        var _bonus = max(0, 20 - abs(fightPos - 50));
        var _mult = 0.5;
        lastJudge = "MISS";
        if (abs(fightPos - 50) <= 5) { _mult = 1.5; lastJudge = "PERFECT"; }
        else if (abs(fightPos - 50) <= 18) { _mult = 1.0; lastJudge = "GOOD"; }
        if (ntllb_has_tag(enemyWeakness, "fight")) _mult += 0.5;
        if (ntllb_has_tag(enemyResist, "fight")) _mult = max(0.1, _mult - 0.25);
        var _raw = (playerAttack + floor(_bonus / 4)) * _mult - enemyDf;
        var _dmg = max(1, floor(_raw));
        if (enemyNonLethal && enemyHp - _dmg <= 0) {
            _dmg = max(0, enemyHp - 1);
            message = "* " + lastJudge + "! It refuses to fall. (" + string(_dmg) + " damage)";
        } else {
            message = "* " + lastJudge + "! You dealt " + string(_dmg) + " damage.";
        }
        enemyHp -= _dmg;
        if (enemyHp <= 0) {
            enemyHp = 0;
            message = (enemyDefeatText != "") ? enemyDefeatText : ntllb_str(encounter, "victoryMessage", "* You won!");
            phase = "victory";
            phaseFrames = 0;
            lastResult = 1;
        } else {
            phase = "result";
            phaseFrames = 0;
        }
        exit;
    }

    if (phase == "result") {
        if (phaseFrames >= 90) {
            ntllb_attack_start();
            phase = "soul";
            phaseFrames = 0;
            message = "* Dodge the bullets!";
        }
        exit;
    }

    if (phase == "soul") {
        if (phaseFrames >= soulDuration) {
            ntllb_attack_end();
            phase = "turnend";
            phaseFrames = 0;
            message = "* The attack is over.";
            exit;
        }
        if (array_length(attackWaves) > 0) {
            while (waveIndex < array_length(attackWaves)) {
                var _w = attackWaves[waveIndex];
                if (phaseFrames < ntllb_num(_w, "at", 0)) break;
                ntllb_bullet_wave(_w);
                waveIndex += 1;
            }
        } else if (bulletEvery > 0 && (phaseFrames mod bulletEvery) == 0) ntllb_bullet_wave();
        exit;
    }

    if (phase == "turnend") {
        if (playerHp <= 0) {
            playerHp = 0;
            message = ntllb_str(encounter, "defeatMessage", "* You lost...");
            phase = "defeat";
            phaseFrames = 0;
            exit;
        }
        var _turns = ntllb_arr(encounter, "turns");
        turnIndex += 1;
        if (turnIndex >= array_length(_turns)) turnIndex = array_length(_turns) - 1;
        if (turnIndex < 0) turnIndex = 0;
        ntllb_apply_turn(id);
        message = ntllb_turn_msg(encounter, turnIndex);
        phase = "command";
        phaseFrames = 0;
        exit;
    }

    if (phase == "victory" || phase == "defeat") {
        if (phaseFrames >= 75) {
            if (phase == "victory") ntllb_finish(lastResult == 3 ? 3 : 1);
            else ntllb_finish(0);
        }
    }
}
""";

        Files["ntllb_controller_draw"] = """
function ntllb_controller_draw()
{
    var _vx = 0;
    var _vy = 0;
    var _vw = room_width;
    var _vh = room_height;
    if (view_enabled) {
        _vx = camera_get_view_x(view_camera[0]);
        _vy = camera_get_view_y(view_camera[0]);
        _vw = camera_get_view_width(view_camera[0]);
        _vh = camera_get_view_height(view_camera[0]);
    }

    // Keep the light-world room visible; the battle is a dim overlays, not a black battle background.
    draw_set_alpha(0.55);
    draw_set_color(make_color_rgb(8, 14, 30));
    draw_rectangle(_vx, _vy, _vx + _vw, _vy + _vh, false);
    draw_set_alpha(1);

    // Top status bar.
    draw_set_color(c_black);
    draw_rectangle(_vx, _vy, _vx + _vw, _vy + 64, false);
    draw_set_color(c_white);
    draw_set_halign(fa_left);
    draw_set_valign(fa_top);
    draw_text(_vx + 20, _vy + 12, playerName + "   LV " + string(playerLv));
    draw_text(_vx + 20, _vy + 34, "HP " + string(playerHp) + " / " + string(playerMaxHp));
    draw_set_color(make_color_rgb(60, 60, 60));
    draw_rectangle(_vx + 170, _vy + 38, _vx + 320, _vy + 48, false);
    draw_set_color(make_color_rgb(240, 200, 60));
    var _hpw = 150 * (playerHp / playerMaxHp);
    if (_hpw < 0) _hpw = 0;
    draw_rectangle(_vx + 170, _vy + 38, _vx + 170 + _hpw, _vy + 48, false);

    // Battle box.
    draw_set_color(make_color_rgb(240, 240, 240));
    draw_rectangle(boxX, boxY, boxX + boxW, boxY + boxH, true);

    // Player on the left.
    var _mc = instance_find(obj_mainchara, 0);
    if (instance_exists(_mc)) {
        draw_sprite_ext(_mc.sprite_index, _mc.image_index, boxX + 70, boxY + boxH / 2 + 18, 2, 2, 0, c_white, 1);
    }

    // Enemy on the right.
    draw_set_halign(fa_center);
    draw_set_color(c_white);
    draw_text(boxX + boxW - 90, boxY + 8, enemyName);
    var _es = asset_get_index(enemySprite);
    if (_es >= 0) {
        draw_sprite_ext(_es, 0, boxX + boxW - 90, boxY + boxH / 2 + 14, 3, 3, 0, c_white, 1);
    } else {
        draw_set_color(make_color_rgb(140, 90, 90));
        draw_rectangle(boxX + boxW - 140, boxY + 40, boxX + boxW - 40, boxY + 140, false);
        draw_set_color(c_white);
        draw_text(boxX + boxW - 90, boxY + 80, "?");
    }
    draw_set_halign(fa_center);
    draw_set_color(c_white);
    draw_text(boxX + boxW - 90, boxY + 24, "HP " + string(enemyHp) + " / " + string(enemyMaxHp));
    if (enemyState != "") draw_text(boxX + boxW - 90, boxY + 40, "STATE " + enemyState);

    // Narration.
    draw_set_halign(fa_left);
    draw_set_valign(fa_top);
    draw_set_color(c_white);
    draw_text_ext(_vx + 60, _vy + _vh - 150, message, 20, _vw - 120);

    // Fight timing bar.
    if (phase == "fight") {
        var _bx = boxX + 30;
        var _bw = boxW - 60;
        var _by = boxY + boxH - 26;
        draw_set_color(make_color_rgb(180, 180, 180));
        draw_rectangle(_bx, _by - 6, _bx + _bw, _by + 6, true);
        var _mx = _bx + _bw * (fightPos / 100);
        draw_set_color(make_color_rgb(255, 220, 80));
        draw_rectangle(_mx - 3, _by - 12, _mx + 3, _by + 12, false);
    }

    // Four command buttons.
    var _cmdW = (_vw - 120) / 4;
    var _cmdY = _vy + _vh - 70;
    for (var _i = 0; _i < 4; _i += 1) {
        var _cx = _vx + 60 + _i * _cmdW;
        if (_i == selected) draw_set_color(make_color_rgb(60, 80, 140));
        else draw_set_color(make_color_rgb(20, 20, 24));
        draw_rectangle(_cx, _cmdY, _cx + _cmdW - 4, _cmdY + 46, false);
        draw_set_color(c_white);
        draw_set_halign(fa_center);
        draw_text(_cx + (_cmdW - 4) / 2, _cmdY + 12, commands[_i]);
    }

    // Command submenus (target / ACT / ITEM / MERCY).
    if (phase == "target" || phase == "actmenu" || phase == "itemmenu" || phase == "mercymenu") {
        var _mw = 380;
        var _rows = 1;
        if (phase == "actmenu") _rows = max(1, array_length(acts));
        if (phase == "itemmenu") _rows = max(1, array_length(items));
        if (phase == "mercymenu") _rows = 2;
        if (phase == "target") _rows = 1;
        var _mh = 34 + _rows * 26;
        var _mx = _vx + (_vw - _mw) / 2;
        var _my = boxY + 24;
        draw_set_alpha(0.92);
        draw_set_color(make_color_rgb(8, 10, 18));
        draw_rectangle(_mx, _my, _mx + _mw, _my + _mh, false);
        draw_set_alpha(1);
        draw_set_color(c_white);
        draw_set_halign(fa_center);
        draw_set_valign(fa_top);
        if (phase == "target") {
            draw_text(_mx + _mw / 2, _my + 8, "TARGET");
            draw_text(_mx + _mw / 2, _my + 34, targetName);
        } else if (phase == "actmenu") {
            draw_text(_mx + _mw / 2, _my + 8, "ACT");
            for (var _i = 0; _i < array_length(acts); _i += 1) {
                var _ok = ntllb_act_available(acts[_i], enemyMercy, playerHp, playerMaxHp, turnIndex, enemyState);
                if (_i == actIndex) draw_set_color(_ok ? make_color_rgb(255, 220, 80) : make_color_rgb(255, 120, 80));
                else draw_set_color(_ok ? c_white : make_color_rgb(140, 140, 140));
                draw_text(_mx + _mw / 2, _my + 34 + _i * 26, ntllb_str(acts[_i], "name", "ACT"));
            }
        } else if (phase == "itemmenu") {
            draw_text(_mx + _mw / 2, _my + 8, "ITEM");
            for (var _i = 0; _i < array_length(items); _i += 1) {
                if (_i == itemIndex) draw_set_color(make_color_rgb(255, 220, 80));
                else draw_set_color(c_white);
                draw_text(_mx + _mw / 2, _my + 34 + _i * 26, ntllb_str(items[_i], "name", "ITEM"));
            }
        } else {
            draw_text(_mx + _mw / 2, _my + 8, "MERCY");
            draw_set_color(mercyIndex == 0 ? make_color_rgb(255, 220, 80) : c_white);
            draw_text(_mx + _mw / 2, _my + 34, "SPARE");
            draw_set_color(mercyIndex == 1 ? make_color_rgb(255, 220, 80) : c_white);
            draw_text(_mx + _mw / 2, _my + 60, "FLEE");
        }
        draw_set_color(c_white);
        draw_text(_mx + _mw / 2, _my + _mh - 20, "left / right, Z confirm");
    }

    if (phase == "victory" || phase == "defeat") {
        draw_set_halign(fa_center);
        draw_set_color(c_white);
        draw_text(_vx + _vw / 2, _vy + _vh / 2 - 10, (phase == "victory" ? "VICTORY" : "DEFEAT"));
    }

    draw_set_halign(fa_left);
    draw_set_valign(fa_top);
    draw_set_alpha(1);
}
""";

        Files["ntllb_finish"] = """
function ntllb_finish(_result)
{
    var _php = playerHp;
    var _eid = is_struct(global.ntllb_pending) ? ntllb_str(global.ntllb_pending, "id", "") : "";
    var _so = asset_get_index("ntllb_soul");
    if (_so >= 0) with (_so) instance_destroy();
    var _bo = asset_get_index("ntllb_bullet");
    if (_bo >= 0) with (_bo) instance_destroy();
    var _saved = global.ntllb_saved;
    var _o = asset_get_index("ntllb_controller");
    if (_o >= 0) { with (_o) instance_destroy(); }
    if (is_struct(_saved)) {
        var _mc = ntllb_get(_saved, "player");
        if (instance_exists(_mc)) {
            _mc.x = ntllb_num(_saved, "x", _mc.x);
            _mc.y = ntllb_num(_saved, "y", _mc.y);
            _mc.visible = ntllb_bool(_saved, "visible", true);
        }
        if (variable_global_exists("interact")) global.interact = ntllb_num(_saved, "interact", 0);
    }
    if (variable_global_exists("hp") && is_array(global.hp) && array_length(global.hp) > 0) {
        global.hp[0] = max(1, _php);
    }
    global.ntllb_active = 0;
    global.ntllb_pending = undefined;
    global.ntllb_saved = undefined;
    global.ntllb_last_result = _result;
    global.ntllb_cooldown = 30;
    ntllb_emit(ntllb_result_name(_result), { id: _eid, result: _result });
    ntllb_emit("end", { id: _eid, result: _result });
    ntl_log("ntllb", "[lightbattle] finished: " + ntllb_result_name(_result));
}
""";

        Files["ntllb_cmd"] = """
function ntllb_cmd(_rest)
{
    var _raw = string_trim(string(_rest));
    var _a = string_lower(_raw);
    if (_a == "" || _a == "list") {
        var _es = ntllb_arr(global.ntllb_cfg, "encounters");
        ntl_console_log("[lightbattle] loaded " + string(array_length(_es)) + " encounter(s):");
        for (var _i = 0; _i < array_length(_es); _i += 1) {
            var _e = _es[_i];
            ntl_console_log("  " + string(_i) + ". " + ntllb_str(_e, "id", "?") + "  [" + ntllb_str(_e, "enemyName", "?") + "]  " + ntllb_str(_e, "name", ""));
        }
        ntl_console_log("usage: lightbattle start <id> | lightbattle stop | lightbattle info");
        return 0;
    }
    if (string_pos("start ", _a) == 1) {
        var _k = string_trim(string_delete(_raw, 1, 6));
        var _e2 = ntllb_find(_k);
        if (!is_struct(_e2)) { ntl_console_log("[lightbattle] not found: " + _k); return 0; }
        ntllb_start(_k);
        return 0;
    }
    if (_a == "stop") {
        if (global.ntllb_active == 1) ntllb_stop(0);
        ntl_console_log("[lightbattle] stopped");
        return 0;
    }
    if (_a == "info") {
        ntl_console_log("[lightbattle] active=" + string(global.ntllb_active) + " lastResult=" + string(global.ntllb_last_result) + " (" + ntllb_result_name(global.ntllb_last_result) + ")");
        return 0;
    }
    ntl_console_log("[lightbattle] unknown: " + _raw + " (list / start <id> / stop / info)");
    return 0;
}
""";
    }
}
