/// ntl_screenshot(name) -- have the game save a screenshot itself (for automated verification)
/// The file lands in the game sandbox directory (game_save_id); returns the actual call result.
var _name = argument[0];
if (string_length(string(_name)) < 4) _name = string(_name) + ".png";
screen_save(_name);
ntl_log("auto", "ntl_screenshot -> " + string(_name) + " (sandbox: " + game_save_id + ")");
return 1;
