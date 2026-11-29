/// ntl_modmenu_slot(view) -- panel view -> the game's submenucoord slot
/// Each view takes its own slot (consistent with the game giving each submenu a submenucoord[id]):
/// main=51 / chapters=52 / langs=53 / mods=54; 51 is also the submenu id meaning "panel open".
var _v = string(argument[0]);
if (_v == "chapters") return 52;
if (_v == "langs") return 53;
if (_v == "mods") return 54;
return 51;
