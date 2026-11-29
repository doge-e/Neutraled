/// ntl_dsmap_keys(map) -- get a ds_map's key array; an empty map / invalid map always returns the empty array []
/// ★ On-device hard pitfall (pinned down 2026-09-26): GameMaker 2023.6's ds_map_keys_to_array(empty map) returns undefined
///   (not an empty array), then array_length(undefined) is undefined too, so
///   `array_length(_keys) - N` crashes the whole game with "DoSub :2: undefined value"
///   (on-device state: root process obj_init_pc Create -> ntl_hook_init, Code Error right at boot).
///   Whenever keys are needed, always use this function; never call ds_map_keys_to_array directly.
var _map = argument[0];
if (!is_real(_map) || _map == 0) return [];
if (!ds_exists(_map, ds_type_map)) return [];
var _keys = ds_map_keys_to_array(_map);
if (is_undefined(_keys)) return [];
return _keys;
