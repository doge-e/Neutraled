/// ntl_agent_instances() —— 把当前房间的全部实例写成 instances.json（供 agent 分析房间构成）
/// 结构：{"n":N,"room":"...","items":[{"obj":"obj_xxx","x":100,"y":200,"idx":0,"depth":-20,"img":3.5}, ...]}
///   img = image_index，用来判断「实例是否真的在跑 Step」（step 命令的验收判据）
/// ★ 不输出 id：GML 2023.6 的实例 id 转字符串是 "ref 100030"（带 ref 前缀），不是纯数字；obj+x+y 已足够定位
/// ★ 全部引号用 chr(34) 构造：GML 的双引号转义不可靠（P1 踩过，值的前引号会被吞）
var _arr = array_create(0, 0);
try
{
    with (all)
    {
        var _rec = array_create(0, 0);
        array_push(_rec, object_get_name(object_index));
        array_push(_rec, x);
        array_push(_rec, y);
        array_push(_rec, id);
        array_push(_rec, depth);
        array_push(_rec, image_index);   // 判活指标：step 推进时动画帧必须变
        array_push(_arr, _rec);
    }
}
catch (e_inst) { return "[instances] 遍历异常: " + string(e_inst); }

var _q = chr(34);
var _n = array_length(_arr);
var _sb = "";
for (var _i = 0; _i < _n; _i += 1)
{
    var _r = _arr[_i];
    var _one = "{" + _q + "obj" + _q + ":" + ntl_agent_esc(_r[0]);
    _one += "," + _q + "x" + _q + ":" + string(round(_r[1]));
    _one += "," + _q + "y" + _q + ":" + string(round(_r[2]));
    _one += "," + _q + "idx" + _q + ":" + string(_i);
    _one += "," + _q + "depth" + _q + ":" + string(_r[4]);
    _one += "," + _q + "img" + _q + ":" + string(real(_r[5]));
    _one += "}";
    if (_i > 0) _sb += ",";
    _sb += _one;
}
var _json = "{" + _q + "n" + _q + ":" + string(_n);
_json += "," + _q + "room" + _q + ":" + ntl_agent_esc(room_get_name(room));
_json += "," + _q + "items" + _q + ":[" + _sb + "]}";
var _ok = ntl_agent_write(ntl_agent_dir() + "instances.json", _json);
if (_ok != 1) return "[instances] 写入失败";
return "[instances] " + string(_n) + " 个实例已写入 instances.json";
