/// ntl_menu_count() -- how many mod-registered panel items there are now
if (!variable_global_exists("ntl_menu_mods")) return 0;
return ds_list_size(global.ntl_menu_mods);