/// ntl_map_verify_all() - batch-verify every converted map
/// Load each map and check: size / collision block count / object layer count, written to the log
ntl_log("mapverify", "[Map verify] function called");
if (!variable_global_exists("ntl_maps")) global.ntl_maps = ds_map_create();

var _dir = program_directory + "Neutraled/kristal-maps/";
ntl_log("mapverify", "[Map verify] dir=" + _dir + " exists=" + string(directory_exists(_dir)));
if (!directory_exists(_dir))
{
    ntl_log("mapverify", "[Error] map directory not found: " + _dir);
    return 0;
}

// Enumerate .map.json
var _files = [];
var _f = file_find_first(_dir + "*.map.json", 0);
while (_f != "" && _f != -1)
{
    array_push(_files, _f);
    _f = file_find_next();
}
file_find_close();

var _n = array_length(_files);
ntl_log("mapverify", "[Map verify] " + string(_n) + " maps");

var _ok = 0;
var _fail = 0;
var _totalColl = 0;
var _totalObjs = 0;
var _bad = [];
var _i = 0;
while (_i < _n)
{
    var _fn = _files[_i];
    var _id = string_replace(_fn, ".map.json", "");
    _i += 1;

    var _mp = ntl_map_load(_id);
    if (ds_map_find_value(_mp, "ok") != 1)
    {
        _fail += 1;
        if (array_length(_bad) < 10) array_push(_bad, _id);
        continue;
    }

    var _w = ds_map_find_value(_mp, "width");
    var _h = ds_map_find_value(_mp, "height");
    var _coll = ds_map_find_value(_mp, "collision");
    var _groups = ds_map_find_value(_mp, "groups");
    var _cc = is_array(_coll) ? array_length(_coll) : 0;
    var _gc = (is_real(_groups) && ds_exists(_groups, ds_type_map)) ? ds_map_size(_groups) : 0;

    // Anomaly detection: size 0 or too large
    if (_w <= 0 || _h <= 0 || _w > 20000 || _h > 20000)
    {
        _fail += 1;
        if (array_length(_bad) < 10) array_push(_bad, _id + "(bad size " + string(_w) + "x" + string(_h) + ")");
        continue;
    }

    _ok += 1;
    _totalColl += _cc;
    _totalObjs += _gc;
}

ntl_log("mapverify", "[Map verify] success " + string(_ok) + " / failed " + string(_fail) +
        "  total collision blocks " + string(_totalColl) + "  total object layers " + string(_totalObjs));
if (array_length(_bad) > 0)
{
    for (var _b = 0; _b < array_length(_bad); _b += 1)
        ntl_log("mapverify", "  anomaly: " + _bad[_b]);
}
return _ok;
