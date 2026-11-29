/// ntl_rt_stash(txt, name) -- the run time directory is not writable right now: **stash** the assembled launch request and retry automatically later
/// ★ User requirement (2026-10-03): in this case no prompt is allowed, and giving up is even less allowed -- repair automatically and continue.
/// The gating section of ntl_root_step.gml calls ntl_rt_retry() about every 20 frames to retry the write.
var _txt = string(argument[0]);
var _name = string(argument[1]);
global.ntl_rt_pending_txt = _txt;
global.ntl_rt_pending_name = _name;
global.ntl_rt_retry_frame = global.ntl_frames;
global.ntl_ext_launching = 1;
global.ntl_ext_wait = 20;
ntl_log("ext", "[rt] Run-time directory is temporarily not writable (save junction may be dangling); the launch request is held and will continue after auto-repair, without bothering the player");
return 1;