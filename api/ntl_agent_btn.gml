/// ntl_agent_btn(op, idx, [frames]) —— 直接写原版输入抽象层 global.input_pressed/held/released
/// 这是最可靠的注入点：obj_time 每帧扫键盘后填充这三个数组，原版所有 button1_p/button2_h 都读它们
/// op: press(1帧按下) | hold(持续) | release | tap(按住 N 帧后自动松开)
var _op = string(argument[0]);
var _i = argument[1];
if (!is_real(_i) || _i < 0 || _i > 20) return "[btn] 非法 index: " + string(_i);
var _tok = "btn" + string(_i);
if (!variable_global_exists("ntl_btn_until")) global.ntl_btn_until = ds_map_create();
if (!variable_global_exists("ntl_btn_frames")) global.ntl_btn_frames = ds_map_create();
if (_op == "press" || _op == "tap")
{
    var _n = 2;
    if (array_length(argument) >= 3) _n = max(1, floor(real(string(argument[2]))));
    ds_map_replace(global.ntl_btn_until, _tok, global.ntl_agent_frame + _n);
    ds_map_replace(global.ntl_btn_frames, _tok, 0);
    global.input_pressed[_i] = 1;
    global.input_held[_i] = 1;
    return "[btn] " + _op + " " + string(_i) + " x" + string(_n) + " 帧（原版输入层）";
}
if (_op == "hold")
{
    ds_map_replace(global.ntl_btn_until, _tok, global.ntl_agent_frame + 999999);
    ds_map_replace(global.ntl_btn_frames, _tok, 0);
    global.input_held[_i] = 1;
    return "[btn] hold " + string(_i) + "（原版输入层）";
}
if (_op == "release")
{
    if (ds_map_exists(global.ntl_btn_until, _tok)) ds_map_delete(global.ntl_btn_until, _tok);
    if (ds_map_exists(global.ntl_btn_frames, _tok)) ds_map_delete(global.ntl_btn_frames, _tok);
    global.input_held[_i] = 0;
    global.input_released[_i] = 1;
    return "[btn] release " + string(_i);
}
return "[btn] 未知操作: " + _op + "（press|hold|release|tap）";
