/// ntl_rt_path(name) —— path of a run-time file (automatically carries the run-time directory prefix shared by this process)
/// when the prefix is unavailable it falls back to a relative path (writes will fail anyway; use ntl_rt_dir() first for an exact decision)
var _nm = string(argument[0]);
var _p = ntl_rt_dir();
if (_p == "") return "Neutraled/" + _nm;
return _p + _nm;