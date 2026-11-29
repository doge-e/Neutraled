/// ntl_ext_launch(chapterMap) -- launch an "external engine chapter" (Kristal and similar projects)
/// Background: Kristal is a LÖVE project (main.lua + conf.lua + data/), with **no GameMaker data.win**,
/// so this run time cannot load it. Rather than port the engine, let the player use its own engine:
/// plugin loading, progress saving and completion checks are all native Kristal behavior -- nothing to emulate.
///
/// ★ Measured: this run time has **no built-in function to start a process** (execute_program / execute_shell /
///   os_start_process / url_open are absent from the data.win string pool), so GML alone cannot start a program.
///   The approach changed to: **write a launch-request file, then quit the game**; the external launcher (GUI / --watch-external)
///   sees the request and starts Kristal.
/// Returns 1 = request written (the caller must return immediately and do no chapter switch)
var _m = argument[0];
if (_m == undefined) return 0;

var _exe = string(ds_map_find_value(_m, "exe"));
var _args = string(ds_map_find_value(_m, "args"));
var _cwd = string(ds_map_find_value(_m, "cwd"));
var _name = string(ds_map_find_value(_m, "name"));
if (_exe == "" || _exe == "undefined")
{
    ntl_log("ext", "[Error] External chapter has no executable path (exe)");
    return 0;
}

// ⚠ ntl_json_esc already returns a **quoted** string ("xxx"), so do not wrap it in chr(34) again,
//   otherwise it becomes ""xxx"" -- that is exactly how invalid JSON got written in testing.
// Note that file_text_write_string writes to disk in the local code page (GBK), so Chinese text gets mangled
//   (measured: the Chinese name of Frostveil was written out as GBK mojibake followed by Frostveil).
//   so only ASCII names go into the request; the launcher reads display names from chapters.json (UTF-8 written by C#, fine).
var _name_ascii = "";
for (var _ni = 1; _ni <= string_length(_name); _ni++) {
    var _nc = string_char_at(_name, _ni);
    if (ord(_nc) < 128) _name_ascii += _nc;
}
var _txt = "{"
    + chr(34) + "exe" + chr(34) + ":" + ntl_json_esc(_exe) + ","
    + chr(34) + "args" + chr(34) + ":" + ntl_json_esc(_args) + ","
    + chr(34) + "cwd" + chr(34) + ":" + ntl_json_esc(_cwd) + ","
    + chr(34) + "name" + chr(34) + ":" + ntl_json_esc(_name_ascii)
    + "}";

// ---- ★ User-reported fix (2026-10-03: "entering a kristal chapter with no save should not prompt; it should auto-repair and continue") ----
// The run-time directory = the game sandbox Neutraled/: relative paths are redirected by GM into %LOCALAPPDATA%\DELTARUNE\,
// which is **a directory junction pointing at <game root>\Neutraled\saves\DELTARUNE**. Once the junction dangles,
// every file write **fails silently** (not even dr-api.log can be written), and the old version only popped "run-time directory not writable" + refused to start.
// Now it changed to: auto-repair first (api/ntl_rt_repair.gml recreates the junction target directory with an absolute path);
// if still not writable, **do not prompt** and stash the request (ntl_rt_stash), letting the gate section retry every ~20 frames (ntl_rt_retry) --
// the watcher process also repairs the junction every 5 seconds, so it is usually fixed within a few hundred milliseconds.
var _pfx = ntl_rt_dir();
if (_pfx == "") ntl_log("rt", "[rt] Run time directory is not writable: the launch request will be held and retried automatically (without bothering the player)");

if (_pfx == "") return ntl_rt_stash(_txt, _name);

// ---- ★ User-reported fix (2026-10-03): clear **leftovers from the previous session** before sending a request ----
//   Symptom (reproduced on hardware at 10:15): after entering an external chapter the chapter selector came back in 0 seconds (log: "0-second return"),
//   and it never muted -- the park resident branch saw external-exited.txt left by the previous session on its first frame
//   and immediately judged that "the external chapter had exited". The same for the running marker external-running.txt (a leftover makes the game think
//   the engine is still open and blocks input). It must be cleaned **before** writing the request: the watcher has not acted yet, so anything deleted is a leftover.
try
{
    if (file_exists(_pfx + "external-exited.txt"))
    {
        file_delete(_pfx + "external-exited.txt");
        ntl_log("ext", "[ext] Cleared the leftover return marker from the previous run: external-exited.txt");
    }
}
catch (e_ntlclr1) { ntl_log("ext", "[ext] Failed to clear the leftover return marker: " + string(e_ntlclr1)); }
try
{
    if (file_exists(_pfx + "external-running.txt"))
    {
        file_delete(_pfx + "external-running.txt");
        ntl_log("ext", "[ext] Cleared the leftover running marker from the previous run: external-running.txt");
    }
}
catch (e_ntlclr2) { ntl_log("ext", "[ext] Failed to clear the leftover running marker: " + string(e_ntlclr2)); }

var _req = _pfx + "launch-request.json";
ntl_ensure_dir(_req);
var _ok = 0;
try
{
    var _f = file_text_open_write(_req);
    if (_f != -1) { file_text_write_string(_f, _txt); file_text_close(_f); _ok = 1; }
}
catch (e) { ntl_log("ext", "[Error] Failed to write the launch request: " + string(e)); }

// Must read back to confirm -- file_text_open_write does not throw on failure, so checking only _ok would falsely report success
if (_ok != 1 || !file_exists(_req))
{
    // The probe passed but writing still fails (permissions / antivirus / disk): likewise **no prompt**, just stash and retry
    ntl_log("ext", "[rt] Launch request was not written to disk: " + _req + " -- holding it instead and retrying after the automatic repair");
    return ntl_rt_stash(_txt, _name);
}
var _fc = -1;
try { _fc = file_text_open_read(_req); } catch (e2) { _fc = -1; }
if (_fc != -1)
{
    var _back = file_text_read_string(_fc);
    file_text_close(_fc);
    // ⚠ In GML, string + real throws "DoAdd :: Execution Error", so string() must be explicit
    ntl_log("ext", "  Request content read back: " + string(string_length(_back)) + " chars");
}

ntl_log("ext", "External chapter " + _name + ": launch request written; exiting the game so the launcher can take over");
ntl_log("ext", "  " + _exe + " " + _args);
// ★ park gate site (2026-09-30): record the frame the request was written on; who judges "waited too long" lives in ntl_root_step.gml
//   when already pending, **do not reset the timer** -- otherwise a few extra Enter presses would mean the "nobody consumed it" check never fires.
if (!variable_global_exists("ntl_ext_launching") || global.ntl_ext_launching != 1)
{
    global.ntl_ext_req_frame = global.ntl_frames;
    global.ntl_ext_confirmed = 0;
    global.ntl_ext_park_seen = 0;
    // ★ F-3 (t25 review): the request file was just read back and confirmed to exist; log here that "this process really did see it exist".
    //   The gate only treats it as consumed by the watcher on an "exists -> gone" transition (the confirm section of api/ntl_root_step.gml),
    //   so "the request never hit disk / was deleted by a third party" is no longer misread as confirmed (false park). Not reset when already pending,
    //   to stop repeated Enter presses from flushing the "already consumed" evidence (same reason as not resetting the timer above).
    global.ntl_ext_req_seen = 1;
}
global.ntl_ext_launching = 1;
global.ntl_ext_wait = 20;
return 1;