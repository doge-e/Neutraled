/// ntl_key_reset() -- align ntl_key_fire's key state **to the current physical state**
/// Purpose: called when switching to the console, when the window regains foreground, and after one action finishes in the panel, so that "a key already held at the moment of switching" is not treated as a new press.
/// ★ Cannot just ds_map_clear(): after clearing, "a key still held right now" is treated as a new press again on the next frame --
///   measured: one Z press in the panel switched the language, and because Z was still held it fired every frame afterwards -> a single key press cycled through all 6 languages once.
///   The right way is to write each tracked key as "current physical state + timer reset to zero": no trigger while held, and a fresh press after release triggers as usual.
if (variable_global_exists("ntl_key_state"))
{
    var _m = global.ntl_key_state;
    var _k = ds_map_find_first(_m);
    while (!is_undefined(_k))
    {
        var _code = real(_k);
        var _now = (ntl_has_focus() && _code > 0 && keyboard_check_direct(_code)) ? 1 : 0;
        ds_map_replace(_m, _k, [_now, 0]);
        _k = ds_map_find_next(_m, _k);
    }
}
return 0;
