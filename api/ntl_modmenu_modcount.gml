/// ntl_modmenu_modcount() -- number of installed mods (shown in the right column of row 6 of the settings menu)
/// called every frame, so it is cached once; refreshed when the panel opens (see ntl_modmenu_open.gml).
if (!variable_global_exists("ntl_modmenu_modcount_cache")) global.ntl_modmenu_modcount_cache = -1;
if (global.ntl_modmenu_modcount_cache < 0) global.ntl_modmenu_modcount_cache = array_length(ntl_modmenu_mods());
return global.ntl_modmenu_modcount_cache;
