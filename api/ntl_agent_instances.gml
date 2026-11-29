/// ntl_agent_instances() -- write all instances of the current room to instances.json (so an agent can analyze room composition)
/// Structure: {"n":N,"room":"...","items":[{"obj":"obj_xxx","x":100,"y":200,"idx":0,"depth":-20,"img":3.5}, ...]}
///   img = image_index, used to tell whether an instance is really running Step (the acceptance criterion for the step command)
/// ★ No id output: in GML 2023.6 an instance id stringifies as "ref 100030" (with a ref prefix), not a plain number; obj+x+y is enough to locate it
/// ★ All quotes are built with chr(34): GML's double-quote escaping is unreliable (hit in P1; the value's leading quote gets swallowed)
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
        array_push(_rec, image_index);   // Liveness metric: the animation frame must change as step advances
        array_push(_arr, _rec);
    }
}
catch (e_inst) { return "[instances] Iteration exception: " + string(e_inst); }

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
if (_ok != 1) return "[instances] Write failed";
return "[instances] " + string(_n) + " instances written to instances.json";
