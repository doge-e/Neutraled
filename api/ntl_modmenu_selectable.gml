/// ntl_modmenu_selectable(i) -- can row i be selected by the cursor (group headings exist for layout only and must be skipped)
/// row structure see ntl_modmenu_rows: kind == 1 is a group heading; out of range / empty row returns 0.
var _r = ntl_modmenu_row(argument[0]);
if (array_length(_r) <= 0) return 0;
if (array_length(_r) < 5) return 1;              // tolerate legacy rows that are only a 4-tuple
return (real(_r[4]) != 1);
