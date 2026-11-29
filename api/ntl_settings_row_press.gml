/// ntl_settings_row_press() -- take over the confirm key of rows 6/7/8 (coord 5/6/7) in the settings menu
/// the builder injects it into obj_darkcontroller's Step (inside the button1 branch, before the vanilla == 0 check):
///   if (ntl_settings_row_press()) { } if (global.submenucoord[30] == 0)
/// ★ why this function exists: the entry row is inserted at vanilla row 6 (coord 5) -- just like mods/deltarune_60_fps'
///   "Mod Settings", the vanilla "Return to Title" / "Back" are shifted to coord 6 / 7.
///   rather than change the vanilla comparison values in three places, the dispatch for the 5/6/7 rows is maintained here in one spot
///   (those two vanilla checks have been changed to 105/106 and never match, see builder/Injector.cs).
/// coord 5 = open the Mod settings panel; coord 6 = vanilla Return to Title; coord 7 = vanilla Back.
/// the return value is only a marker for "taken over"; the caller then runs the vanilla branch as usual (5/6/7 are not in it, so nothing else fires).
if (!variable_global_exists("submenu")) return 0;
if (!variable_global_exists("submenucoord")) return 0;
if (global.submenu != 30) return 0;

var _c = global.submenucoord[30];
if (_c == 5)
{
    ntl_modmenu_open();
    return 1;
}
if (_c == 6)
{
    global.submenu = 34;    // vanilla: Return to Title (confirm returns to the title)
    return 1;
}
if (_c == 7)
{
    m_quit = 1;             // vanilla: Back (close the settings menu, back to the game)
    cancelnoise = 1;
    return 1;
}
return 0;
