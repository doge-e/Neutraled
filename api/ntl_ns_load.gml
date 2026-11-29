/// ntl_ns_load() -- build the namespace mapping from api-registry.json
///  Note: always read JSON fields with variable_struct_get (the struct.field form is unreliable under UTMT compilation)
///  global.ntl_ns       : ds_map "ns.func" -> the actual script asset name
///  global.ntl_ns_const : ds_map "ns.CONST" -> value
///  global.ntl_mods_info: array [{id,name,author,ns}]

global.ntl_ns = ds_map_create();
global.ntl_ns_const = ds_map_create();
global.ntl_mods_info = [];

// * Prefer the "run time slim registry" (contains only the mods section, ~10 KB).
//   the full api-registry.json is ~1 MB / 20k lines, and the line-by-line concatenation below is O(n^2),
//   measured as a 19.6 second stall on real hardware (the main cause of a 22.5 second total start-up).
var _path = program_directory + "Neutraled/ns-registry.json";
if (!file_exists(_path)) _path = program_directory + "Neutraled/api-registry.json";
if (!file_exists(_path))
{
    ntl_log("ns", "API registry not found (namespace calls unavailable): " + _path);
    return 0;
}

var _txt = "";
var _f = file_text_open_read(_path);
while (!file_text_eof(_f))
{
    _txt += file_text_read_string(_f);
    file_text_readln(_f);
    if (!file_text_eof(_f)) _txt += chr(10);
}
file_text_close(_f);

ntl_log("ns", "registry text: " + string(string_length(_txt)) + " chars / source " + _path);

var _j = undefined;
try { _j = json_parse(_txt); }
catch (e) { ntl_log("ns", "[Error] api-registry.json parse failed"); return 0; }
if (_j == undefined || !is_struct(_j)) { ntl_log("ns", "[Error] api-registry.json parse result is invalid"); return 0; }

var _mods = variable_struct_get(_j, "mods");
if (_mods == undefined || !is_array(_mods))
{
    ntl_log("ns", "[Error] api-registry.json is missing the mods array");
    return 0;
}

var _n = array_length(_mods);
var _fnCount = 0;
var _cCount = 0;

try
{
    for (var _i = 0; _i < _n; _i += 1)
    {
        var _m = _mods[_i];
        if (!is_struct(_m)) continue;

        var _ns = string(variable_struct_get(_m, "ns"));
        var _id = string(variable_struct_get(_m, "id"));

        var _info = ds_map_create();
        ds_map_add(_info, "id", _id);
        ds_map_add(_info, "name", string(variable_struct_get(_m, "name")));
        ds_map_add(_info, "author", string(variable_struct_get(_m, "author")));
        ds_map_add(_info, "ns", _ns);
        global.ntl_mods_info[_i] = _info;

        // exported functions
        var _fns = variable_struct_get(_m, "functions");
        if (_fns == undefined || !is_array(_fns)) _fns = [];
        var _fc = array_length(_fns);
        for (var _k = 0; _k < _fc; _k += 1)
        {
            var _fn = _fns[_k];
            if (!is_struct(_fn)) continue;
            var _key = _ns + "." + string(variable_struct_get(_fn, "Name"));
            var _script = string(variable_struct_get(_fn, "script"));
            if (ds_map_exists(global.ntl_ns, _key)) ds_map_replace(global.ntl_ns, _key, _script);
            else ds_map_add(global.ntl_ns, _key, _script);
            _fnCount += 1;
        }

        // exported constants
        var _cs = variable_struct_get(_m, "constants");
        if (_cs == undefined || !is_array(_cs)) _cs = [];
        var _cc = array_length(_cs);
        for (var _k2 = 0; _k2 < _cc; _k2 += 1)
        {
            var _c = _cs[_k2];
            if (!is_struct(_c)) continue;
            var _ckey = _ns + "." + string(variable_struct_get(_c, "Name"));
            var _cval = variable_struct_get(_c, "Value");
            if (ds_map_exists(global.ntl_ns_const, _ckey)) ds_map_replace(global.ntl_ns_const, _ckey, _cval);
            else ds_map_add(global.ntl_ns_const, _ckey, _cval);
            _cCount += 1;
        }
    }
}
catch (e3)
{
    var _m3 = "unknown";
    try { _m3 = string(e3.message); } catch (e4) { ntl_log("ns", "[ntl] ntl_ns_load.gml:95 failed to read the exception message: " + string(e4)); }
    ntl_log("ns", "[Error] namespace load exception: " + _m3);
    return 0;
}

ntl_log("ns", "namespace loaded: " + string(_n) + " mods / " + string(_fnCount) + " exported functions / " + string(_cCount) + " constants");
return _n;
