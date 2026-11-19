/// ntl_face_read(path) —— 读文本文件（UTF-8 → string）。
/// buffer_load 比 file_text_* 稳（不丢行尾、不吃 BOM 以外的东西）。
/// 由 ntl_face_scan 读取 Neutraled/faces/index.json 用。裸函数体形式（见 ntl_face_scan 的注释）。
var _path = string(argument[0]);
var _b = buffer_load(_path);
if (_b < 0) return "";
var _s = "";
try { _s = buffer_read(_b, buffer_string); } catch (e) { _s = ""; }
buffer_delete(_b);
return _s;
