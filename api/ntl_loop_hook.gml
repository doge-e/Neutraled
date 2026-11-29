/// ntl_loop_hook(phase, handler) -- main loop takeover
///   phase: "step" / "draw" / "begin" / "end"
/// a mod can use it to take full control of every frame (replacing the whole render pipeline, for example)
/// passing "" as the handler unregisters it
var _phase = string(argument[0]);
var _handler = string(argument[1]);

if (!variable_global_exists("ntl_loop_hooks")) global.ntl_loop_hooks = ds_map_create();
ds_map_replace(global.ntl_loop_hooks, _phase, _handler);
if (_handler == "") ntl_log("loop", "Canceled " + _phase + " takeover");
else ntl_log("loop", "Took over " + _phase + " -> " + _handler);
return 1;
