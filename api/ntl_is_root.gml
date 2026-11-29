/// ntl_is_root() -- is the current process the root process of the "top-level chapter select"?
/// criteria (in order of reliability):
///   ① the build manifest written at deploy time, <working_directory>Neutraled/scope.json, with target == "root"
///      (the builder writes it next to mods.json; the only source that does not rely on guessing)
///   ② normalised working_directory == program_directory ⇒ this process is running the game root build
///   ⚠ the old criterion "working_directory does not contain the substring chapter" has two holes (2026-09-26 audit):
///     a) the install path itself contains "chapter" (e.g. E:\games\chapter_test\DELTARUNE) → root is judged to be a chapter process
///        (the selector screen is not drawn at all, autoskip does not run);
///     b) the build directory name does not contain "chapter" (standalone chapters/timelines, e.g. ntl_timeline_4_test_timelineforest_forest)
///        → the chapter process is judged root → ntl_autoskip **throws the player into an official chapter** (ntl_autoskip.gml:54-59).
///   so the path is only a secondary hint, and the criterion became equality with program_directory instead of a substring.
if (!variable_global_exists("ntl_is_root_cache"))
{
    var _sc = ntl_product_scope();
    if (_sc != "") global.ntl_is_root_cache = (_sc == "root") ? 1 : 0;
    else
    {
        var _wd = string_lower(string_replace_all(string(working_directory), "/", "\\"));
        var _pd = string_lower(string_replace_all(string(program_directory), "/", "\\"));
        while (string_length(_wd) > 1 && string_char_at(_wd, string_length(_wd)) == "\\") _wd = string_delete(_wd, string_length(_wd), 1);
        while (string_length(_pd) > 1 && string_char_at(_pd, string_length(_pd)) == "\\") _pd = string_delete(_pd, string_length(_pd), 1);
        global.ntl_is_root_cache = (_wd == _pd) ? 1 : 0;
    }
}
return global.ntl_is_root_cache;
