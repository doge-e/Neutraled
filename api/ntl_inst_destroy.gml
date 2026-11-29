/// ntl_inst_destroy(inst) —— destroy an instance (mods can remove anything in the game)
var _inst = argument[0];
if (!instance_exists(_inst)) return 0;
instance_destroy(_inst);
return 1;
