/// ntl_console_power_tick() —— 强力指令的每帧驱动（god / 单帧推进 / watch）
if (!variable_global_exists("ntl_paused")) global.ntl_paused = 0;
if (!variable_global_exists("ntl_step_frames")) global.ntl_step_frames = 0;
if (!variable_global_exists("ntl_step_armed")) global.ntl_step_armed = 0;

// 冻结状态下的单帧推进 —— ★ 两阶段实现（2026-11-15 实测修复）
// 旧实现把 activate_all() 和 deactivate_all() 放在同一帧里：本函数由 obj_ntl_core 的
// Step 事件（api/events/Step_1.gml:78）调用，而它在本帧事件链的末尾执行 —— 激活后
// 当帧再没有其他对象能跑 Step，下一帧又立刻被冻回去，于是「step n」等同于什么都没做
// （实测 pause 后 step 60，前后截图 md5 完全相同）。
// 现在拆成两阶段：奇数帧只激活（armed=0 → 1），偶数帧才消耗一帧预算并在预算归零时
// 重新冻结。代价是 n 帧推进需要 n+1 帧真实时间，但每一帧都真的跑到了。
if (global.ntl_paused == 1 && global.ntl_step_frames > 0)
{
    if (global.ntl_step_armed == 0)
    {
        try { instance_activate_all(); global.ntl_step_armed = 1; }
        catch (e_act) { ntl_log("power", "单帧推进: 激活实例失败 " + string(e_act)); }
    }
    else
    {
        global.ntl_step_frames -= 1;
        if (global.ntl_step_frames <= 0)
        {
            try { instance_deactivate_all(true); global.ntl_step_armed = 0; }
            catch (e_deact) { ntl_log("power", "单帧推进: 重新冻结失败 " + string(e_deact)); }
        }
    }
}

// speed 目标值维持（2026-11-17）：见 ntl_console_power.gml 的 speed 分支注释。
// 单独设一次会被别处改回原值，这里每帧压回去；speed 1 / 未设置时不干预。
if (variable_global_exists("ntl_speed_target") && is_real(global.ntl_speed_target) && global.ntl_speed_target > 0)
{
    try
    {
        if (game_get_speed(gamespeed_fps) != global.ntl_speed_target) game_set_speed(global.ntl_speed_target, gamespeed_fps);
    }
    catch (e_spd) { }
}

// 延时脚本队列（autorun 里的 sleep）：每帧推进，到点执行
if (variable_global_exists("ntl_script_queue") && array_length(global.ntl_script_queue) > 0)
{
    var _q = global.ntl_script_queue;
    var _keep2 = [];
    for (var _qi = 0; _qi < array_length(_q); _qi += 1)
    {
        var _it = _q[_qi];
        var _left2 = _it[0] - 1;
        if (_left2 <= 0)
        {
            try { ntl_console_exec(string(_it[1])); }
            catch (e)
            {
                ntl_console_log(ntl_ts("au.delay_fail", [_it[1], e]));
                // ★ 缺陷 3 修复：同一错误必须落盘 dr-api.log —— 无人值守的 autorun
                //   （sleep N 之后的命令）失败时只进内存控制台等于无迹可查。
                ntl_log("console", "[延时命令失败] " + string(_it[1]) + " → " + string(e));
            }
        }
        else array_push(_keep2, [_left2, _it[1]]);
    }
    global.ntl_script_queue = _keep2;
}

// freeze：每帧把指定变量锁成指定值（不填值 = 首次记下当前值后保持）
if (variable_global_exists("ntl_freeze") && array_length(global.ntl_freeze) > 0)
{
    var _fzn = array_length(global.ntl_freeze);
    for (var _fi2 = 0; _fi2 < _fzn; _fi2 += 1)
    {
        var _fe2 = global.ntl_freeze[_fi2];
        var _sc2 = string(_fe2[0]);
        var _vr2 = string(_fe2[1]);
        var _vl2 = _fe2[2];
        try
        {
            if (_sc2 == "global")
            {
                if (variable_global_exists(_vr2))
                {
                    if (is_undefined(_vl2)) { _vl2 = variable_global_get(_vr2); global.ntl_freeze[_fi2][2] = _vl2; }
                    variable_global_set(_vr2, _vl2);
                }
            }
            else
            {
                var _oi2 = asset_get_index(_sc2);
                if (_oi2 >= 0)
                {
                    var _in2 = instance_find(_oi2, 0);
                    if (_in2 != noone && variable_instance_exists(_in2, _vr2))
                    {
                        if (is_undefined(_vl2)) { _vl2 = variable_instance_get(_in2, _vr2); global.ntl_freeze[_fi2][2] = _vl2; }
                        variable_instance_set(_in2, _vr2, _vl2);
                    }
                }
            }
        }
        catch (e)
        {
            // 只报一次，避免每帧刷日志
            if (!variable_global_exists("ntl_freeze_err")) global.ntl_freeze_err = "";
            var _emsg = string(e);
            if (global.ntl_freeze_err != _emsg)
            {
                global.ntl_freeze_err = _emsg;
                ntl_log("power", "freeze 锁定失败 " + _sc2 + "." + _vr2 + " → " + _emsg);
            }
        }
    }
}

// 无敌：每帧把 HP 拉满
if (variable_global_exists("ntl_god") && global.ntl_god == 1)
{
    // ★ 2026-09-28 实测事故修复：本 tick 跑在 obj_ntl_core 的 Step 事件里，
    //   ntl_console_exec 的 try/catch 兜不到这里 ⇒ 一旦 hp_fill 抛错，游戏当场 Code Error。
    //   现在出错就自动关掉无敌，并把原因写进控制台与 dr-api.log。
    try { ntl_console_hp_fill(); }
    catch (e)
    {
        global.ntl_god = 0;
        ntl_log("power", "god: 每帧拉满 HP 失败，已自动关闭无敌: " + string(e));
        try { ntl_console_log(ntl_ts("god.auto_off", [string(e)])); } catch (e2) {}
    }
}

// watch：逐帧把变量值写进日志（不动控制台，避免刷屏）
if (variable_global_exists("ntl_watch") && array_length(global.ntl_watch) > 0)
{
    var _keep = [];
    var _wn = array_length(global.ntl_watch);
    for (var _i = 0; _i < _wn; _i += 1)
    {
        var _w = global.ntl_watch[_i];
        var _obj = string(_w[0]);
        var _var = string(_w[1]);
        var _left = _w[2];
        var _val = "(无实例)";
        var _oi = asset_get_index(_obj);
        if (_oi >= 0)
        {
            var _inst = instance_find(_oi, 0);
            if (_inst != noone)
            {
                if (variable_instance_exists(_inst, _var)) _val = string(variable_instance_get(_inst, _var));
                else _val = "(无此变量)";
            }
        }
        ntl_log("watch", _obj + "." + _var + " = " + _val + "   剩余 " + string(_left) + " 帧");
        _left -= 1;
        if (_left > 0) array_push(_keep, [_obj, _var, _left]);
    }
    global.ntl_watch = _keep;
}

// 「跳过剧情」引擎（skipstory 命令）：每帧驱动，见 api/ntl_skip_story.gml
try { ntl_skip_story("tick"); } catch (e_skip) {
    if (!variable_global_exists("ntl_skip_err_n")) global.ntl_skip_err_n = 0;
    global.ntl_skip_err_n += 1;
    if (global.ntl_skip_err_n <= 3) ntl_log("skip", "tick 抛异常: " + string(e_skip));
}

// 剧情快照自动采集（每进入一个新房间存一份，供 warp 应用）：见 api/ntl_snap.gml
try { ntl_snap("tick"); } catch (e_snap) { }

return 0;
