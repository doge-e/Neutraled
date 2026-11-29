/// ntl_inst_find(objName) - find all instances of an object by name (returns an array)
var _name = string(argument[0]);
var _obj = asset_get_index(_name);
if (_obj < 0) return [];
var _out = [];
var _n = instance_number(_obj);
for (var _i = 0; _i < _n; _i += 1) array_push(_out, instance_find(_obj, _i));
return _out;
