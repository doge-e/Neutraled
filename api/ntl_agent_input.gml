/// ntl_agent_input(sub) —— 执行虚拟键注入：down|up|tap <键>
/// 返回一行人类可读的结果（进 outbox）。
var _s = string_trim(string(argument[0]));
if (_s == "") return "[input] 需要子命令：down|up|tap <键>";
var _args = ntl_live_split_args(_s);
if (string_lower(string(_args[0])) == "stop")
{
    if (variable_global_exists("ntl_vk_rep_vk")) global.ntl_vk_rep_vk = -1;
    return "[input] 已停止自动连按";
}
if (array_length(_args) < 2) return "[input] 用法：down|up|tap|repeat <键> [帧数]";
var _op = string_lower(string(_args[0]));
var _vk = ntl_agent_vk(_args[1]);
if (_vk < 0) return "[input] 不认识的键：" + string(_args[1]);

if (!variable_global_exists("ntl_vk_down")) global.ntl_vk_down = ds_map_create();
if (!variable_global_exists("ntl_vk_press")) global.ntl_vk_press = ds_map_create();
if (!variable_global_exists("ntl_vk_release")) global.ntl_vk_release = ds_map_create();
if (!variable_global_exists("ntl_vk_autoup")) global.ntl_vk_autoup = ds_map_create();

var _k = string(_vk);
var _f = global.ntl_agent_frame;

if (_op == "down" || _op == "press" || _op == "hold")
{
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    // hold 带帧数 = 按住 N 帧后自动松开（原来 hold 并进 down 分支、不调度 autoup，永不松开）
    if (_op == "hold" && array_length(_args) >= 3)
    {
        var _hn = max(2, floor(real(string(_args[2]))));
        ds_map_replace(global.ntl_vk_autoup, _k, _f + _hn);
        return "[input] hold " + string(_args[1]) + " (vk " + _k + ", 按住 " + string(_hn) + " 帧)";
    }
    return "[input] down " + string(_args[1]) + " (vk " + _k + ")";
}
if (_op == "up" || _op == "release")
{
    ds_map_replace(global.ntl_vk_down, _k, 0);
    ds_map_replace(global.ntl_vk_release, _k, _f);
    return "[input] up " + string(_args[1]) + " (vk " + _k + ")";
}
if (_op == "advance")
{
    // 每 period 帧自动 tap 一次，共 n 次。用于高速推进对话（比逐个 tap 快 5-10 倍）。
    var _n2 = 30;
    if (array_length(_args) >= 3) _n2 = max(1, floor(real(string(_args[2]))));
    var _per = 20;
    if (array_length(_args) >= 4) _per = max(6, floor(real(string(_args[3]))));
    global.ntl_agent_adv_vk = _vk;
    global.ntl_agent_adv_n = _n2;
    global.ntl_agent_adv_period = _per;
    global.ntl_agent_adv_next = _f + 2;
    global.ntl_agent_adv_ticks = 0;
    return "[input] advance " + string(_args[1]) + " x" + string(_n2) + " (周期 " + string(_per) + " 帧)";
}
if (_op == "repeat")
{
    // 自动连按：以 hold 帧为周期持续产生「按下->松开」边沿，直到 _n 帧后自动停。
    // 用于高速推进对话（单次 tap 常被对象执行顺序吃掉边沿，实测 6 次才推一句）。
    var _n = 120;
    if (array_length(_args) >= 3) _n = max(8, floor(real(string(_args[2]))));
    var _gap = 12;
    if (array_length(_args) >= 4) _gap = max(2, floor(real(string(_args[3]))));
    global.ntl_vk_rep_vk = _vk;
    global.ntl_vk_rep_until = _f + _n;
    global.ntl_vk_rep_hold = 4;
    global.ntl_vk_rep_gap = _gap;
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    ds_map_replace(global.ntl_vk_autoup, _k, _f + 4);
    return "[input] repeat " + string(_args[1]) + " (vk " + _k + ", " + string(_n) + " 帧自动连按，周期 " + string(4 + _gap) + " 帧)";
}
if (_op == "tap")
{
    // 按住时长：默认 8 帧（约 133ms，接近真人轻击）。2 帧太短 —— 实测游戏在 2 帧内
    // 收不到（对话/菜单毫无反应），8 帧稳定生效。可以写 "input tap z 20" 自定义帧数。
    var _hold = 8;
    if (array_length(_args) >= 3) _hold = max(2, floor(real(string(_args[2]))));
    ds_map_replace(global.ntl_vk_down, _k, 1);
    ds_map_replace(global.ntl_vk_press, _k, _f);
    ds_map_replace(global.ntl_vk_autoup, _k, _f + _hold);
    return "[input] tap " + string(_args[1]) + " (vk " + _k + ", 按住 " + string(_hold) + " 帧)";
}
return "[input] 不认识的子命令：" + _op + "（可用 down|up|tap）";
