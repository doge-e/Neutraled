/// ntl_api_version_check(modApiVersion) - check whether the API version a mod declares is compatible
/// mod.json may declare "api_version": "1.0" - warn when the major version does not match
var _want = string(argument[0]);
var _cur = global.ntl_version;      // e.g. "1.0.0"
if (_want == "") return 1;

// A version without a decimal point (e.g. "1") is also treated as the major version - otherwise string_pos returns 0 and string_copy yields an empty string, causing a false report
var _wp = string_pos(".", _want);
var _cp = string_pos(".", _cur);
var _wMaj = (_wp > 1) ? string_copy(_want, 1, _wp - 1) : _want;
var _cMaj = (_cp > 1) ? string_copy(_cur, 1, _cp - 1) : _cur;
if (_wMaj == _cMaj) return 1;

ntl_log("api", "[Warning] API version declared by mod " + _want + " differs in major version from current " + _cur + "; may be incompatible");
return 0;
