"""Arcade base-pack hair link masks -> hairlinks.json (next to arcphys.json in ArcadeOutfits; ArcSwingHair.cs, -swingarchair).
For every character pack /g/chr/cNN/cNN.pac, dynamics.pac > dynamics_data*: per unit its type and, per bone, the collider ids
its particle tests (coll_export.dyn_file merged_masks: eb880, bone over strand over unit). The ids are the character's collider
slots; the records are in coll.json (base copies "base:collision_data_*hair*", the outfit's own copies win: f4480 / f5ce0).
An outfit unit of the same name replaces the base unit (f5670 skips the base one in its second pass); those come from the
outfit's coll.json links at runtime.
usage (host venv via tools/pyhost/hostrun.py --map /g=<arcade data> --map /t=<pac tools>): hairlinks_export.py <out.json>"""
import sys, os, json
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from coll_export import arc, dyn_file

out = {}
for cn in sorted(os.listdir("/g/chr")):
    p = "/g/chr/%s/%s.pac" % (cn, cn)
    if not (cn.startswith("c") and os.path.exists(p)): continue
    base = arc(open(p, "rb").read())
    if "dynamics.pac" not in base: continue
    bd = arc(base["dynamics.pac"]); units = {}; last = None
    for n in sorted(bd):
        if not n.startswith("dynamics_data"): continue
        cols, links, lim, last = dyn_file(bd[n], "base:" + n, last)
        for l in links:
            units[l["unit"]] = dict(type=l["type"], bones={b: sorted(int(i) for i in d) for b, d in l["merged_masks"].items()})
    if units: out[cn] = units
json.dump(out, open(sys.argv[1], "w"), indent=0, sort_keys=True)
print("hairlinks:", len(out), "characters,", sum(len(v) for v in out.values()), "units")
