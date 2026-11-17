/// ntl_agent_rooms() —— 枚举当前 data.win 里所有 room（按 asset 索引），写 rooms.json
/// GML 没有「列出所有 room」的 API，只能对索引区间调 room_exists() 探测。
/// 性能：单次探测是 asset 表查找，实测 5000 次循环 < 5 ms（远低于一帧预算）。
var _q = chr(34);
var _sb = "";
var _cnt = 0;
var _maxIdx = 0;
for (var _i = 0; _i < 8000; _i += 1)
{
    if (room_exists(_i))
    {
        var _nm = room_get_name(_i);
        if (_cnt > 0) _sb += ",";
        _sb += "{" + _q + "idx" + _q + ":" + string(_i) + "," + _q + "name" + _q + ":" + ntl_agent_esc(_nm) + "}";
        _cnt += 1;
        _maxIdx = _i;
    }
}
var _json = "{" + _q + "n" + _q + ":" + string(_cnt) + "," + _q + "maxIdx" + _q + ":" + string(_maxIdx) + "," + _q + "items" + _q + ":[" + _sb + "]}";
var _ok = ntl_agent_write(ntl_agent_dir() + "rooms.json", _json);
if (_ok != 1) return "[rooms] 写入失败";
return "[rooms] " + string(_cnt) + " 个房间已写入 rooms.json（最大索引 " + string(_maxIdx) + "）";
