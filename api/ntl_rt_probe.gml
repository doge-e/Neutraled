/// ntl_rt_probe(prefix) —— probes whether the run-time directory prefix is writable (prefix looks like "Neutraled/" or "E:/.../Neutraled/")
/// Returns 1 = a file could be written (the probe deletes it right after writing); 0 = it could not be written
/// ★ GM file write failures are **silent** (file_text_open_write does not throw), so this must be decided by reading back.
/// Path behavior (verified 2026-10-03): relative paths are redirected into the game sandbox <game_save_id>
///   (%LOCALAPPDATA%\DELTARUNE\ = a directory junction pointing to <game root>\Neutraled\saves\DELTARUNE);
///   absolute paths are used as-is (absolute write artifacts such as <install area>\Neutraled\logs\*.txt all land in the install area).
var _pre = string(argument[0]);
if (string_length(_pre) <= 0) return 0;
if (string_char_at(_pre, string_length(_pre)) != "/") _pre = _pre + "/";
var _pf = _pre + ".rw-probe";
var _ok = 0;
// Make sure the directory exists first (this step also fails on a dangling junction, which does not change the probe semantics)
try { ntl_ensure_dir(_pf); } catch (e_rtd) { }
try
{
    var _f = file_text_open_write(_pf);
    if (_f != -1) { file_text_write_string(_f, "ok"); file_text_close(_f); }
    if (file_exists(_pf))
    {
        _ok = 1;
        file_delete(_pf);
    }
}
catch (e_rtp) { _ok = 0; }
return _ok;