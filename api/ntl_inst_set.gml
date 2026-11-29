/// ntl_inst_set(inst, varName, value) —— set any variable on any instance (full control)
var _inst = argument[0];
var _name = string(argument[1]);
var _v = (argument_count > 2) ? argument[2] : undefined;
if (!instance_exists(_inst)) return 0;
// ★ F5 wiring ntl_sprite_resolve: when writing sprite_index, resolve the replacement registered via ntl_sprite_replace,
//   otherwise after a mod reskins something sprite_index still points at the original sprite and the replacement never shows.
if (_name == "sprite_index" && is_real(_v)) _v = ntl_sprite_resolve(_v);
try { variable_instance_set(_inst, _name, _v); return 1; } catch (e) { return 0; }
