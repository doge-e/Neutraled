import sys, json
sys.path.insert(0, r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled\tools")
from agentctl import Agent
a = Agent()
st = a.state()
keys = ("frame","scope","room","roomIdx","roomW","roomH","instances","paused","exclusive","chapter","plot","darkzone","name","fps")
print(json.dumps({k: st.get(k) for k in keys}, ensure_ascii=False))
print("msg:", json.dumps(st.get("msg"), ensure_ascii=False))
print("choice:", json.dumps(st.get("choice"), ensure_ascii=False))
print("party:", json.dumps(st.get("party"), ensure_ascii=False))
print("flagLen:", st.get("flagLen"))
fl = st.get("flags") or []
print("nonzero flags:", [(i,v) for i,v in enumerate(fl) if v][:60])
print("state keys:", sorted(st.keys()))
