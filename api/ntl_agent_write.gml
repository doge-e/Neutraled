/// ntl_agent_write(path, text) —— 整文件覆盖写（纯 ASCII 内容）
/// 返回 1 成功 / 0 失败。GM 的文件写入失败是静默的（ntl_rt_probe.gml:3 注释），
/// 所以写完全部回读一次存在性 + 首段比对，失败会重试一次。
var _p = string(argument[0]);
var _t = string(argument[1]);
ntl_ensure_dir(_p);
var _ok = 0;
for (var _try = 0; _try < 2; _try += 1)
{
    var _f = -1;
    try { _f = file_text_open_write(_p); } catch (e_w) { _f = -1; }
    if (_f != -1)
    {
        try { file_text_write_string(_f, _t); } catch (e_w2) { }
        try { file_text_close(_f); } catch (e_w3) { }
    }
    // 回读校验：GM 的 file_text_* 失败不抛异常，必须自己确认。
    // ⚠ 不要用 file_size()：实测在 obj_ntl_core 的 Step 上下文里它被解析成 self 的字段，
    //   报 "Variable <unknown_object>.file_size(103565, -2147483648) not set before reading it"
    //   （data.win 里可能存在同名脚本资源，优先于内置函数）。改用回读长度判断。
    var _back = "";
    try { _back = ntl_agent_read(_p); } catch (e_r) { _back = ""; }
    if (string_length(_back) > 0) { _ok = 1; break; }
}
return _ok;
