# count lightmap mode-2 meshes (feature digit C == 2) in every <outfit>/arcshade.json and how many lack their lightmap
import os, sys, json, collections
R = sys.argv[1]
n = miss = lit = 0; names = collections.Counter(); misses = []
for o in sorted(os.listdir(R)):
    f = os.path.join(R, o, "arcshade.json")
    if not os.path.isfile(f): continue
    for m in json.load(open(f, encoding="utf-8"))["meshes"]:
        sh = m.get("sh") or ""
        if len(sh) != 8 or sh[2] != "2": continue
        n += 1; names[sh + (" lit" if m["v10"] & 0x10 else " unlit")] += 1
        if not m.get("lgt"): miss += 1; misses.append((o, m["name"]))
print("mode-2 meshes", n, "without lightmap", miss, misses[:10]); print(dict(names))
