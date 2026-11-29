/// ntl_rt_repair() -- make the run time directory (game sandbox "Neutraled/") writable again
/// returns the usable prefix ("Neutraled/" or <install area>/Neutraled/); returns "" if it cannot be repaired
/// ★ user's main complaint (2026-10-03): "entering the kristal chapter without a save must not prompt, it should auto-repair and continue"
/// incident: %LOCALAPPDATA%\DELTARUNE is a directory junction to <game root>\Neutraled\saves\DELTARUNE;
///   once the target directory under saves is deleted the junction dangles, and Windows **cannot create files through a dangling junction** --
///   launch-request.json / external-*.txt markers / dr-api.log all fail silently (the player only sees "clicked and nothing happened").
/// fix: recreate the junction target directory <game root>\Neutraled\saves\<save area name>\Neutraled\ with an **absolute path**
///   (absolute paths are not redirected by the sandbox; see the path notes in ntl_rt_probe.gml).
var _pd = string(program_directory);
_pd = string_replace_all(_pd, chr(92), "/");
if (string_length(_pd) > 0 && string_char_at(_pd, string_length(_pd)) != "/") _pd = _pd + "/";

// ① already fine (the vast majority of cases, only one extra probe file of a few dozen bytes)
if (ntl_rt_probe("Neutraled/") == 1) return "Neutraled/";

// ② only the Neutraled subdirectory is missing (the junction is valid): just recreate it
try { ntl_ensure_dir("Neutraled/.rw-probe"); } catch (e_rt0) { }
if (ntl_rt_probe("Neutraled/") == 1) return "Neutraled/";

// ③ dangling junction: recreate the target directory as agreed
var _base = _pd;
if (string_pos("chapter", string_lower(ntl_rt_savename(_pd))) == 1)
{
    var _up = ntl_rt_parentdir(_pd);
    if (_up != "") _base = _up;
}
var _nm = ntl_rt_savename();
if (_nm != "")
{
    var _tgt = _base + "Neutraled/saves/" + _nm + "/Neutraled/.rw-probe";
    try { ntl_ensure_dir(_tgt); } catch (e_rt1) { ntl_log("fs", "[rt] Failed to create save directory: " + string(e_rt1)); }
    if (ntl_rt_probe("Neutraled/") == 1)
    {
        ntl_log("rt", "[Repair] Save junction target directory is missing (dangling); auto-created: " + _base + "Neutraled/saves/" + _nm + "/");
        return "Neutraled/";
    }
    ntl_log("rt", "[rt] Still not writable after creation (junction target elsewhere?): " + _base + "Neutraled/saves/" + _nm + "/");
}
else
{
    ntl_log("rt", "[rt] Cannot get the save-area directory name (game_save_id=" + string(game_save_id) + "), cannot create the junction target");
}

// ④ fallback: the install area (the daemon also polls <install area>\Neutraled\launch-request.json)
if (ntl_rt_probe(_pd + "Neutraled/") == 1)
{
    ntl_log("rt", "[rt] Save area not writable, falling back to install-area prefix: " + _pd + "Neutraled/");
    return _pd + "Neutraled/";
}
return "";