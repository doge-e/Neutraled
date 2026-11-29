/// ntl_inst_create(objName, x, y, depth) -- create an instance of any object at run time
/// mods use it to conjure things out of thin air in the game (NPCs, items, effects...)
var _name = string(argument[0]);
var _x = (argument_count > 1) ? real(argument[1]) : 0;
var _y = (argument_count > 2) ? real(argument[2]) : 0;
var _d = (argument_count > 3) ? real(argument[3]) : 0;

var _obj = asset_get_index(_name);
if (_obj < 0 || !object_exists(_obj))
{
    ntl_log("inst", "[Error] Object does not exist: " + _name);
    return noone;
}
var _inst = instance_create_depth(_x, _y, _d, _obj);
ntl_log("inst", "Instance created " + _name + " @(" + string(_x) + "," + string(_y) + ") id=" + string(_inst));
return _inst;
