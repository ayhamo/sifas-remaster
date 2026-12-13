import json, os, collections
st = collections.defaultdict(list); per = collections.defaultdict(dict)
for fo in sorted(os.listdir("/a")):
    p = "/a/%s/coll.json" % fo
    if not os.path.exists(p): continue
    j = json.load(open(p))
    for c in j["colliders"]:
        if c["source"].startswith("base"): continue
        if c["shape"] in ("ellipsoid", "hoop"): st[c["class"]].append(max(c["radii"]))
        if c["shape"] == "hip_rings": st["Hip"] += [max(r) for r in c["radii"]]
        if c["shape"] == "legs": st["Legs r_main"] += c["radii"]
        if c["class"] in ("Hip", "Legs") : per[fo.split("_")[0]].setdefault(c["name"], set()).add(json.dumps(c["params"].get("raw_left", c["offsets"])))
for k, v in st.items():
    v.sort(); print("%-14s n=%4d min %.3f p50 %.3f max %.3f" % (k, len(v), v[0], v[len(v)//2], v[-1]))
for m in ["c1", "c2", "c3", "c9"]:
    print(m, {k: len(v) for k, v in per[m].items()})
