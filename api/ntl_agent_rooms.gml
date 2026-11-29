/// ntl_agent_rooms() -- enumerate every room in the current data.win (by asset index) and write rooms.json
/// GML has no API to "list all rooms", so the index range has to be probed with room_exists().
/// Performance: a single probe is an asset table lookup, measured at < 5 ms for 5000 iterations (far below one frame's budget).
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
if (_ok != 1) return "[rooms] write failed";
return "[rooms] " + string(_cnt) + " rooms written to rooms.json (max index " + string(_maxIdx) + ")";
