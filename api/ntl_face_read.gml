/// ntl_face_read(path) -- read a text file (UTF-8 -> string).
/// buffer_load is steadier than file_text_* (loses no line endings, swallows nothing beyond the BOM).
/// Used by ntl_face_scan to read Neutraled/faces/index.json. Bare function body form (see the comment in ntl_face_scan).
var _path = string(argument[0]);
var _b = buffer_load(_path);
if (_b < 0) return "";
var _s = "";
try { _s = buffer_read(_b, buffer_string); } catch (e) { _s = ""; }
buffer_delete(_b);
return _s;
