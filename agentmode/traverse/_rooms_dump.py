import json, re
p = r"C:\Program Files (x86)\Steam\steamapps\common\DELTARUNE\Neutraled\agent\rooms.json"
j = json.load(open(p, encoding="utf-8"))
items = j["items"]
print("sample:", json.dumps(items[0], ensure_ascii=False)[:200])
names = [ (r.get("name") if isinstance(r, dict) else r) for r in items ]
pat = re.compile(r"test|debug|failsafe|dummy", re.I)
test = [n for n in names if n and pat.search(n)]
print("test/debug rooms:", len(test), "/", len(names))
for n in test: print("   ", n)