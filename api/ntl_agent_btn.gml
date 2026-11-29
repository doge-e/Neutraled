/// ntl_agent_btn(op, idx, [frames]) -- write straight into the vanilla input abstraction layer global.input_pressed/held/released
/// This is the most reliable inject point: obj_time fills these three arrays after scanning the keyboard each frame, and every vanilla button1_p/button2_h reads them
/// op: press(pressed for 1 frame) | hold(sustained) | release | tap(held for N frames then auto-released)
var _op = string(argument[0]);
var _i = argument[1];
if (!is_real(_i) || _i < 0 || _i > 20) return "[btn] invalid index: " + string(_i);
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
    return "[btn] " + _op + " " + string(_i) + " x" + string(_n) + " frames (vanilla input layer)";
}
if (_op == "hold")
{
    ds_map_replace(global.ntl_btn_until, _tok, global.ntl_agent_frame + 999999);
    ds_map_replace(global.ntl_btn_frames, _tok, 0);
    global.input_held[_i] = 1;
    return "[btn] hold " + string(_i) + " (vanilla input layer)";
}
if (_op == "release")
{
    if (ds_map_exists(global.ntl_btn_until, _tok)) ds_map_delete(global.ntl_btn_until, _tok);
    if (ds_map_exists(global.ntl_btn_frames, _tok)) ds_map_delete(global.ntl_btn_frames, _tok);
    global.input_held[_i] = 0;
    global.input_released[_i] = 1;
    return "[btn] release " + string(_i);
}
return "[btn] unknown operation: " + _op + " (press|hold|release|tap)";
