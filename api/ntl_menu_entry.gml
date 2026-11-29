/// ntl_menu_entry(i) - fetch the ds_map of mod panel item i (returns -1 when out of range); used inside the panel
if (!variable_global_exists("ntl_menu_mods")) return -1;
if (argument[0] < 0 || argument[0] >= ds_list_size(global.ntl_menu_mods)) return -1;
return ds_list_find_value(global.ntl_menu_mods, argument[0]);