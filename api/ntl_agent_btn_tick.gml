/// ntl_agent_btn_tick() —— 每帧维持 agent 注入的原版输入层按键
/// 必须在 obj_time 之后执行才能覆盖它的清零；实测 Step_1 在 obj_time 之后（见报告）
if (!variable_global_exists("ntl_btn_until")) exit;
var _k = ds_map_keys_to_array(global.ntl_btn_until);
if (!is_array(_k)) exit;
var _n = array_length(_k);
for (var _x = 0; _x < _n; _x += 1)
{
    var _tok = _k[_x];
    var _idx = real(string_delete(_tok, 1, 3));
    var _until = ds_map_find_value(global.ntl_btn_until, _tok);
    var _fr = ds_map_find_value(global.ntl_btn_frames, _tok) + 1;
    ds_map_replace(global.ntl_btn_frames, _tok, _fr);
    if (global.ntl_agent_frame >= _until)
    {
        global.input_held[_idx] = 0;
        global.input_released[_idx] = 1;
        ds_map_delete(global.ntl_btn_until, _tok);
        ds_map_delete(global.ntl_btn_frames, _tok);
    }
    else
    {
        global.input_held[_idx] = 1;
        if (_fr <= 2) global.input_pressed[_idx] = 1;
    }
}
