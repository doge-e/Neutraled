/// ntl_map_test() -- minimal end-to-end test: load one Kristal map and show its state
if (file_exists(program_directory + "Neutraled/kristal-maps/before_palace.png"))
{
    var _mp = ntl_map_load("before_palace");
    if (ds_map_find_value(_mp, "ok") == 1)
    {
        ntl_log("map", "Minimal loop: map loaded " +
                string(ds_map_find_value(_mp, "width")) + "x" + string(ds_map_find_value(_mp, "height")) +
                " collision blocks " + string(array_length(ds_map_find_value(_mp, "collision"))));
        global.ntl_test_map = _mp;
    }
}
return 0;
