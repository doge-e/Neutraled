/// ntl_agent_autoup_tick() —— handle the automatic release of a tap (called every frame from ntl_agent_tick)
if (!variable_global_exists("ntl_vk_autoup")) return 0;
var _keys = ntl_dsmap_keys(global.ntl_vk_autoup);
for (var _i = 0; _i < array_length(_keys); _i += 1)
{
    var _k = string(_keys[_i]);
    var _due = ds_map_find_value(global.ntl_vk_autoup, _k);
    if (global.ntl_agent_frame >= _due)
    {
        ds_map_replace(global.ntl_vk_down, _k, 0);
        ds_map_replace(global.ntl_vk_release, _k, global.ntl_agent_frame);
        ds_map_delete(global.ntl_vk_autoup, _k);
        // repeat: after expiry, if still inside the auto-repeat window, produce one more edge
        if (variable_global_exists("ntl_vk_rep_vk"))
        {
            if (global.ntl_vk_rep_vk > 0 && string(global.ntl_vk_rep_vk) == _k && global.ntl_agent_frame < global.ntl_vk_rep_until)
            {
                ds_map_replace(global.ntl_vk_down, _k, 1);
                ds_map_replace(global.ntl_vk_press, _k, global.ntl_agent_frame);
                var _gap2 = 12;
                if (variable_global_exists("ntl_vk_rep_gap")) _gap2 = global.ntl_vk_rep_gap;
                ds_map_replace(global.ntl_vk_autoup, _k, global.ntl_agent_frame + global.ntl_vk_rep_hold + _gap2);
            }
        }
    }
}
return 0;
