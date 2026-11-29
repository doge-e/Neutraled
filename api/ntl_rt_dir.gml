/// ntl_rt_dir() —— the run-time directory prefix used uniformly by this process (with a trailing "/"); returns "" when none is usable
/// ★ It must be cached: the request file and the external-*.txt markers must land in the **same** directory, and switching the prefix midway makes them invisible to each other.
///   Only success is cached; on failure retry only every 30 frames (Step_1 checks external-running.txt every frame,
///   so without throttling it would do a full round of directory creation + probe writes every frame on a dangling junction).
if (!variable_global_exists("ntl_frames")) global.ntl_frames = 0;
if (variable_global_exists("ntl_rt_prefix"))
{
    var _c = string(global.ntl_rt_prefix);
    if (string_length(_c) > 0) return _c;
}
if (variable_global_exists("ntl_rt_last_try") && (global.ntl_frames - real(global.ntl_rt_last_try)) < 30) return "";
global.ntl_rt_last_try = global.ntl_frames;
var _p = ntl_rt_repair();
if (_p != "") global.ntl_rt_prefix = _p;
return _p;