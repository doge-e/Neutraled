/// ntl_rt_retry() -- retry a pending launch request: repair the run time directory again, write when it works
/// returns 1 = written out (the caller rejoins the normal pending flow)
///          0 = not repaired yet, keep waiting
///          2 = still not writable after the limit (900 frames ≈15 seconds), give up and let the caller show the fallback hint
if (!variable_global_exists("ntl_rt_pending_txt")) return 0;
var _txt = string(global.ntl_rt_pending_txt);
if (string_length(_txt) <= 0) return 0;
if (!variable_global_exists("ntl_rt_retry_frame")) global.ntl_rt_retry_frame = global.ntl_frames;
var _waited = global.ntl_frames - real(global.ntl_rt_retry_frame);
if (_waited >= 900) return 2;

// allow a fresh probe (ntl_rt_dir caches on success; here the cache is cleared and the throttle released)
global.ntl_rt_prefix = "";
global.ntl_rt_last_try = -9999;
var _pfx = ntl_rt_dir();
if (_pfx == "") return 0;

var _req = _pfx + "launch-request.json";
ntl_ensure_dir(_req);
try { if (file_exists(_req)) file_delete(_req); } catch (e_rtr0) { }
var _ok = 0;
try
{
    var _f = file_text_open_write(_req);
    if (_f != -1) { file_text_write_string(_f, _txt); file_text_close(_f); _ok = 1; }
}
catch (e_rtr) { ntl_log("ext", "[Error] Failed to rewrite startup request: " + string(e_rtr)); }
if (_ok != 1 || !file_exists(_req)) return 0;

// rejoin the normal pending flow: the request really did reach disk, the gate side confirms consumption by the daemon via "exists -> gone"
global.ntl_ext_req_frame = global.ntl_frames;
global.ntl_ext_confirmed = 0;
global.ntl_ext_park_seen = 0;
global.ntl_ext_req_seen = 1;
ntl_rt_stash_clear();
ntl_log("rt", "[Repair] Runtime directory repaired automatically, startup request rewritten: " + _req + " (pending " + string(_waited) + " frames)");
return 1;