// ntl_hook(event_name, handler_script) -- subscribe to an event (handler is a script asset index or a function)
// Returns the subscription id (returns -1 on failure)
var _ev = string(argument[0]);
var _fn = argument[1];
if (!variable_global_exists("ntl_hooks")) global.ntl_hooks = ds_map_create();
// ★ Companion to defect 1: the docs (docs/CHAPTER_DEV.md:147) warn that "a bare script name silently returns -1"; this adds a log trace
if (is_undefined(_fn)) { ntl_log("hook", "[Subscribe failed] " + _ev + " handler is undefined (script name not resolved? use asset_get_index(\"...\") first, then hook it)"); return -1; }

var _list = ds_map_find_value(global.ntl_hooks, _ev);
if (is_undefined(_list))
{
    _list = ds_list_create();
    ds_map_add(global.ntl_hooks, _ev, _list);
}
ds_list_add(_list, _fn);
// ★ Companion to defect 1: log the subscription action (happens only on subscribe, not every frame).
//   so "ntl_hook returned 0 yet nobody ran" is instantly visible in dr-api.log.
ntl_log("hook", "[Subscribe] " + _ev + " (subscriber #" + string(ds_list_size(_list)) + ")");
return ds_list_size(_list) - 1;
