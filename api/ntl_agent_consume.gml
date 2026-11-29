/// ntl_agent_consume(inboxText) -- parse and execute a batch of commands
/// inbox format (plain ASCII, one per line):
///     #<seq>            <- batch number, must increase monotonically; <= the already processed batch number means the whole batch is ignored
///     state
///     input tap z
/// Each command's reply text is written to outbox.ndjson (one JSON per line).
var _txt = string(argument[0]);
var _lines = string_split(_txt, chr(10));
if (array_length(_lines) < 1) return 0;
var _head = string_trim(string(_lines[0]));
if (string_length(_head) < 2 || string_copy(_head, 1, 1) != "#") return 0;
var _seq = real(string_delete(_head, 1, 1));
if (!is_real(_seq)) return 0;
if (_seq <= global.ntl_agent_in_seq) return 0;
global.ntl_agent_in_seq = _seq;

var _dir = ntl_agent_dir();
var _outbox = _dir + "outbox.ndjson";
var _nrun = 0;
for (var _i = 1; _i < array_length(_lines); _i += 1)
{
    var _ln = string_trim(string(_lines[_i]));
    if (_ln == "") continue;
    if (string_copy(_ln, 1, 1) == "#") continue;
    var _res = ntl_agent_cmd(_ln);
    var _rec = "{" + ntl_agent_kv("seq", string(_seq)) + "," + ntl_agent_kv("i", string(_i)) + "," + ntl_agent_kv("cmd", ntl_agent_esc(_ln)) + "," + ntl_agent_kv("out", ntl_agent_esc(_res)) + "}";
    ntl_agent_append(_outbox, _rec);
    _nrun += 1;
}
ntl_agent_append(_dir + "event.log", "consume seq=" + string(_seq) + " cmds=" + string(_nrun));
return _nrun;
