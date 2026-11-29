/// ntl_root_pages() -- total page count (7 entries per page, based on the display list length)
if (!variable_global_exists("ntl_ch_display")) return 1;
var _total = array_length(global.ntl_ch_display);
var _need = (_total + 6) div 7;
if (_need < 1) _need = 1;
return _need;
