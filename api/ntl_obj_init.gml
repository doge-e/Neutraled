/// ntl_obj_init() - initialize the Kristal object instance manager
if (!variable_global_exists("ntl_objects")) global.ntl_objects = ds_list_create();
if (!variable_global_exists("ntl_obj_count")) global.ntl_obj_count = 0;
return 1;
