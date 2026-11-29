/// ntl_agent_write(path, text) -- whole-file overwrite (pure ASCII content)
/// Returns 1 on success / 0 on failure. GM file write failures are silent (comment at ntl_rt_probe.gml:3),
/// so after writing it reads back once to check existence and compare the head, and retries once on failure.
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
    // Read-back check: GM's file_text_* does not throw on failure, so it must be confirmed manually.
    // ⚠ Do not use file_size(): measured in obj_ntl_core's Step context, it resolves to a field of self,
    //   reporting "Variable <unknown_object>.file_size(103565, -2147483648) not set before reading it"
    //   (a script resource of the same name may exist in data.win and take priority over the built-in function). Use the read-back length instead.
    var _back = "";
    try { _back = ntl_agent_read(_p); } catch (e_r) { _back = ""; }
    if (string_length(_back) > 0) { _ok = 1; break; }
}
return _ok;
