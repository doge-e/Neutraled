/// ntl_perf_test() -- performance benchmark: compare the overhead of native GML and the Lua interpreter
/// Results go to the log ([perf] prefix) for external comparison
ntl_log("perf", "===== 性能基准开始 =====");

// --- 1) Native GML: 100k integer additions ---
var _t0 = current_time;
var _sum = 0;
for (var _i = 1; _i <= 100000; _i += 1) _sum += _i;
var _gmlAdd = current_time - _t0;

// --- 2) Native GML: 100k function calls ---
var _t1 = current_time;
for (var _j = 1; _j <= 100000; _j += 1) { var _x = ntl_perf_noop(); }
var _gmlCall = current_time - _t1;

// --- 3) Native GML: 10k string concatenations ---
var _t2 = current_time;
var _s = "";
for (var _k = 1; _k <= 10000; _k += 1) _s = string(_k);
var _gmlStr = current_time - _t2;

ntl_log("perf", "GML 原生: 10万次累加=" + string(_gmlAdd) + "ms  10万次调用=" + string(_gmlCall) +
                "ms  1万次字符串=" + string(_gmlStr) + "ms");

// --- 4) Lua interpreter: the same operations (reported after the ntl_perf_lua script runs) ---
global.ntl_perf_gml_add = _gmlAdd;
global.ntl_perf_gml_call = _gmlCall;
global.ntl_perf_gml_str = _gmlStr;
global.ntl_perf_ready = 1;
global.ntl_perf_t = current_time;   // Time source for the Lua side to read (a plain global variable)
ntl_log("perf", "GML 基准完成，等待 Lua 基准...");
return 1;
