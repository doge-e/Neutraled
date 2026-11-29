/// ntl_modmenu_row(i) -- data of row i in the current view: [label, value, desc, grayed, kind, action]
/// The only source of the row list is ntl_modmenu_rows() (order / text / count are defined only there, so changing a row never misses drawing or input);
/// This function only fetches one row by index. Out of range returns an empty array.
/// Old callers read only the first 4 elements (label / value / desc / grayed); the new kind/action are at the end, backward compatible.
var _rows = ntl_modmenu_rows();
var _i = real(argument[0]);
if (_i < 0 || _i >= array_length(_rows)) return [];
return _rows[_i];
