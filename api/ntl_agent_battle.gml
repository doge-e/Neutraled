/// ntl_agent_battle() - export the real attributes of the enemy slots in the current battle (the real-machine acceptance criterion for the MER fix)
/// Criterion: monstername must be the name configured by MER (Bloxer/Hathy), not "Enemy"; monstertype must be 0
/// ★ Field names verified against the decompiled ch1 source (scr_monstersetup.gml:5-26): monstername/monstermaxhp/
///   monsterhp/monsterat/monsterdf/monstertype/canact/actname - not global.name/maxhp
var _q = chr(34);
var _sb = "";
var _cnt = 0;
for (var _i = 0; _i < 8; _i += 1)
{
    var _nm = "";
    var _mt = -1;
    var _hp = -1;
    var _mhp = -1;
    var _at = -1;
    var _df = -1;
    try { if (array_length(global.monstername) > _i) _nm = string(global.monstername[_i]); } catch (e1) { _nm = ""; }
    try { if (array_length(global.monstertype) > _i) _mt = real(global.monstertype[_i]); } catch (e2) { _mt = -1; }
    try { if (array_length(global.monsterhp) > _i) _hp = real(global.monsterhp[_i]); } catch (e3) { _hp = -1; }
    try { if (array_length(global.monstermaxhp) > _i) _mhp = real(global.monstermaxhp[_i]); } catch (e4) { _mhp = -1; }
    try { if (array_length(global.monsterat) > _i) _at = real(global.monsterat[_i]); } catch (e5) { _at = -1; }
    try { if (array_length(global.monsterdf) > _i) _df = real(global.monsterdf[_i]); } catch (e6) { _df = -1; }
    if (string_length(_nm) <= 0 && _mt < 0) continue;
    var _acts = "";
    try
    {
        if (array_length(global.actname) > _i)
        {
            var _row = global.actname[_i];
            if (is_array(_row))
            {
                for (var _j = 0; _j < array_length(_row); _j += 1)
                {
                    var _s = string(_row[_j]);
                    if (string_length(_s) <= 0) continue;
                    if (string_length(_acts) > 0) _acts += ",";
                    _acts += ntl_agent_esc(_s);
                }
            }
        }
    }
    catch (e7) { _acts = ""; }
    if (_cnt > 0) _sb += ",";
    _sb += "{" + _q + "slot" + _q + ":" + string(_i);
    _sb += "," + _q + "name" + _q + ":" + ntl_agent_esc(_nm);
    _sb += "," + _q + "monstertype" + _q + ":" + string(_mt);
    _sb += "," + _q + "hp" + _q + ":" + string(_hp);
    _sb += "," + _q + "maxhp" + _q + ":" + string(_mhp);
    _sb += "," + _q + "at" + _q + ":" + string(_at);
    _sb += "," + _q + "df" + _q + ":" + string(_df);
    _sb += "," + _q + "acts" + _q + ":[" + _acts + "]}";
    _cnt += 1;
}
var _json = "{" + _q + "n" + _q + ":" + string(_cnt) + "," + _q + "enemies" + _q + ":[" + _sb + "]}";
var _ok = ntl_agent_write(ntl_agent_dir() + "battle.json", _json);
if (_ok != 1) return "[battleinfo] write failed";
return "[battleinfo] " + string(_cnt) + " enemy slots written to battle.json";
