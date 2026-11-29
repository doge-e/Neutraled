/// ntl_product_scope() -- the "deploy target name" of the build this process belongs to: root / chapter1..5 / standalone chapter (a timeline's srcChapter)
/// Source: <working_directory>Neutraled/scope.json, written by the builder into **every build directory** at deploy time:
///       { "version": 1, "target": "chapter1" } (the same place in builder/Program.cs that writes mods.json)
///
/// ⚠ Why it must come from a file and not from guessing (2026-09-26 audit + hardware logs):
///   - all builds share one exe => program_directory is always the game root; only working_directory distinguishes a build;
///   - the old code guessed scope from "the digits after the first chapter in the path", but timeline build directory names
///     like ntl_timeline_9_ntl_chapter_c3a8e36c4_c3a8e36c4 have an underscore after chapter -> guessing fails ->
///     it fell back to config.auto_chapter, which never updates with the build => mod scripts from other builds got loaded
///     (the bridge function is not in this build -> [live] [error] unknown function: <slug>_hooks), and with auto_chapter=0 nothing loaded at all;
///   - the same manifest also frees ntl_is_root() from the "does the path contain chapter" substring test.
///
/// Returns "" when unreadable (external chapter exe / old deployed build); the caller falls back on its own.
if (!variable_global_exists("ntl_scope_cache"))
{
    global.ntl_scope_cache = "";
    var _p = string(working_directory) + "Neutraled/scope.json";
    if (file_exists(_p))
    {
        try
        {
            var _j = json_parse(ntl_live_file_read(_p));
            if (_j != undefined && variable_struct_exists(_j, "target"))
            {
                var _t = variable_struct_get(_j, "target");
                if (is_string(_t) && string_length(_t) > 0) global.ntl_scope_cache = string_lower(_t);
            }
        }
        catch (e) { global.ntl_scope_cache = ""; }
    }
}
return global.ntl_scope_cache;
