/// ntl_agent_write_state() - build the state snapshot and write <agent>/state.json (returns 1/0)
var _json = ntl_agent_state();
var _p = ntl_agent_dir() + "state.json";
var _ok = ntl_agent_write(_p, _json);
if (_ok == 1) ntl_agent_write(ntl_agent_dir() + "state.stamp", string(global.ntl_agent_frame));
return _ok;
