/// ntl_config_paths() -- array of candidate paths for Neutraled/config.json (save area first, game root last)
/// ★ Why two paths (evidence from an on-device probe on 2026-09-27; do not change back to a single path):
///   · Chapter builds (chapterN_windows/data.win) read/write the game root <program_directory>Neutraled/config.json;
///   · The root build (the launcher data.win shipped with the game) carries the GameMaker file sandbox:
///       writing a bundle path -> actually lands in the save area <game_save_id>Neutraled/config.json;
///       reading a bundle path -> shadowed whenever a file of the same name exists in the save area (per-file shadowing:
///       reading Neutraled/mods/ in the same launch still hits the real bundle, because the save area has no mods directory).
///   Measured: in the root stage program_directory is clearly the game root, yet reading config.json returns the save area copy's content.
/// -> The read path naturally differs between the two stages, so: **read both** (the latter = game root takes priority), **write both**.
var _a = [];
var _save = string(game_save_id) + "Neutraled/config.json";
array_push(_a, _save);
var _bundle = program_directory + "Neutraled/config.json";
if (_bundle != _save) array_push(_a, _bundle);
return _a;
