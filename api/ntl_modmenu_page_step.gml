/// ntl_modmenu_page_step() -- input for the Mod settings page (submenu 51), written to match the game's own submenu
/// Injected by the builder into obj_darkcontroller's Step (inside the menuno==5 block, at the same level as submenu==34, runs every frame).
/// Key bindings match the game: up/down move the cursor (movenoise + wrap-around), Z/Enter confirms (button1_p + onebuffer<0),
/// X goes back (button2_p + twobuffer<0, back to the settings menu); the language row additionally supports left/right quick switching
/// (the official submenu 36 frame selection does the same thing).
/// ★ onebuffer/twobuffer are the game's own key buffers: they must be reused here, otherwise the same key press
///   is eaten a second time by the panel on the frame it opens.
/// ★ Changes in this pass:
///   - cursor movement goes through ntl_modmenu_move(): it skips group headers (pure layout rows are not selectable) and no longer relies on hard-coded row numbers;
///   - the confirm action is dispatched on **the row's own action** ("chapters"/"mods"/"lang"/"deploy"/"close"/"script:<name>"),
///     no longer hard-coded as _coord == 0/1/2/3 -- once group headers are inserted into the main list, the indexes drift;
///   - mod registrations are called by **script name** (ntl_menu_run_script), not computed from an index (group headers shift the indexes);
///   - the row cache is cleared after every key press (toggle values/counts change, so the cache must not lie).
if (!variable_global_exists("submenu") || global.submenu != 51) return 0;
if (!variable_global_exists("submenucoord")) return 0;

var _view = variable_global_exists("ntl_modmenu_view") ? string(global.ntl_modmenu_view) : "main";
var _slot = ntl_modmenu_slot(_view);
if (array_length(global.submenucoord) <= _slot) global.submenucoord[_slot] = 0;   // vanilla only initialises 0..35 (for i<36 in Create), so we fill in 51+ ourselves
var _n = ntl_modmenu_count();
if (_n <= 0) return 0;

var _coord = real(global.submenucoord[_slot]);
if (_coord < 0) _coord = 0;
if (_coord >= _n) _coord = _n - 1;
// Switching views or an old save can leave the cursor on a group header: move to the next selectable row (otherwise Z lands on a row with no action)
if (!ntl_modmenu_selectable(_coord)) _coord = ntl_modmenu_move(_coord, 1);

if (up_p())
{
    movenoise = 1;
    _coord = ntl_modmenu_move(_coord, -1);      // wrap around + skip group headers
}
if (down_p())
{
    movenoise = 1;
    _coord = ntl_modmenu_move(_coord, 1);
}
global.submenucoord[_slot] = _coord;

var _row = ntl_modmenu_row(_coord);
var _act = (array_length(_row) > 5) ? string(_row[5]) : "";

// The "UI language" row: left/right switch directly, no need to open a list
if (_view == "main" && _act == "lang")
{
    if (left_p())  { ntl_modmenu_lang_cycle(-1); global.ntl_modmenu_rows_cache = undefined; return 1; }
    if (right_p()) { ntl_modmenu_lang_cycle(1);  global.ntl_modmenu_rows_cache = undefined; return 1; }
}

if (button2_p() && twobuffer < 0)
{
    twobuffer = 2;
    if (_view == "main")
    {
        ntl_modmenu_close();       // back to the settings menu (submenu 30)
    }
    else
    {
        global.ntl_modmenu_view = "main";
        global.ntl_modmenu_rows_cache = undefined;
        cancelnoise = 1;
    }
    return 1;
}

if (button1_p() && onebuffer < 0)
{
    onebuffer = 2;
    twobuffer = 2;
    selectnoise = 1;
    global.ntl_modmenu_rows_cache = undefined;      // toggle values/counts change, so recompute the row list

    if (_view == "main")
    {
        if (_act == "chapters")
        {
            global.ntl_modmenu_view = "chapters";
            global.submenucoord[52] = 0;
        }
        else if (_act == "mods")
        {
            global.ntl_modmenu_mods = ntl_modmenu_mods();
            global.ntl_modmenu_view = "mods";
            global.submenucoord[54] = 0;
        }
        else if (_act == "lang")
        {
            // Enter the language list: put the cursor on the current language (so "which one is in use" is visible)
            global.ntl_modmenu_view = "langs";
            var _list = ntl_lang_list();
            var _cur = string_lower(string(global.ntl_lang));
            var _idx = 0;
            for (var _i = 0; _i < array_length(_list); _i += 1)
            {
                if (string_lower(string(_list[_i])) == _cur) _idx = _i;
            }
            global.submenucoord[53] = _idx;
        }
        else if (_act == "deploy")
        {
            ntl_modmenu_deploy();
        }
        else if (_act == "close")
        {
            ntl_modmenu_close();
        }
        else if (string_pos("script:", _act) == 1)
        {
            // A panel row registered by a mod: run its action script (the mod developer interface ntl_menu_add)
            if (ntl_menu_run_script(string_delete(_act, 1, 7)) == 0)
            {
                global.ntl_modmenu_msg = ntl_t("menu.mods_ro");
                global.ntl_modmenu_msg_frames = 90;
            }
        }
    }
    else if (_view == "langs")
    {
        var _codes = ntl_lang_list();
        if (_coord >= 0 && _coord < array_length(_codes)) ntl_modmenu_lang_set(_codes[_coord]);
        global.ntl_modmenu_view = "main";
        global.ntl_modmenu_rows_cache = undefined;
        global.submenucoord[51] = ntl_modmenu_find_action("lang");      // return to the main list with the cursor on the "UI language" row (no hard-coded index)
    }
    else if (_view == "chapters")
    {
        ntl_modmenu_goto(_coord);
    }
    else
    {
        global.ntl_modmenu_msg = ntl_t("menu.mods_ro");     // the mods view is read-only
        global.ntl_modmenu_msg_frames = 120;
    }
    return 1;
}
return 0;
