/// ntl_face_scan() —— 读 Neutraled/faces/index.json，把每张替换图载入并登记。返回成功条数。
/// 幂等：重复调用会先清空旧表（热重载 / 控制台命令都靠这个刷新）。
/// 注意：本文件是「裸函数体」形式（没有 function 包裹、参数用 argument[]）——
///   这是 Neutraled api 目录的约定；写成 function xxx() {...} 会走 UTMT 的函数定义路径，
///   注入后变成空壳脚本（调用返回 0、函数体不执行），实测表现为「头像不画、也没有报错」。
var _dir = program_directory + "Neutraled/faces/";
var _idx = _dir + "index.json";

if (!variable_global_exists("ntl_face_swap")) global.ntl_face_swap = ds_map_create();
ds_map_clear(global.ntl_face_swap);
global.ntl_face_on = 0;

if (!file_exists(_idx))
{
    ntl_log("res", "[头像] 没有 " + _idx + "（跳过自定义头像）");
    return 0;
}

var _j = undefined;
try { _j = json_parse(ntl_face_read(_idx)); } catch (e)
{
    ntl_log("res", "[头像] index.json 解析失败: " + string(e));
    return 0;
}
if (_j == undefined || !variable_struct_exists(_j, "swaps")) return 0;

var _list = variable_struct_get(_j, "swaps");
var _n = 0;
for (var _i = 0; _i < array_length(_list); _i += 1)
{
    var _it = _list[_i];
    if (_it == undefined) continue;
    var _name = variable_struct_exists(_it, "sprite") ? string(variable_struct_get(_it, "sprite")) : "";
    var _sub  = variable_struct_exists(_it, "sub") ? real(variable_struct_get(_it, "sub")) : -1;
    var _file = variable_struct_exists(_it, "file") ? string(variable_struct_get(_it, "file")) : "";
    if (_name == "" || _file == "") continue;

    var _spr = asset_get_index(_name);
    if (_spr < 0 || !sprite_exists(_spr))
    {
        ntl_log("res", "[头像] 本章没有精灵 " + _name + "（跳过 " + _file + "）");
        continue;
    }
    var _p = _dir + _file;
    if (!file_exists(_p))
    {
        ntl_log("res", "[头像] 缺图 " + _p);
        continue;
    }
    var _new = ntl_sprite_from_file(_p);
    if (_new < 0) continue;
    // 原点对齐原图，避免画出来位置偏
    try { sprite_set_offset(_new, sprite_get_xoffset(_spr), sprite_get_yoffset(_spr)); } catch (e) {}
    ds_map_replace(global.ntl_face_swap, string(_spr) + "#" + string(_sub), _new);
    _n += 1;
}
global.ntl_face_on = (_n > 0) ? 1 : 0;
ntl_log("res", "[头像] 自定义头像 " + string(_n) + " 张已载入（" + _dir + "）");
return _n;
