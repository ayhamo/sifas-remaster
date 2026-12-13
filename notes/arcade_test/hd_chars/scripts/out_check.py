"""Whole-folder check of the installed arcade outfits (OUTFITS.md), read-only.

python -I out_check.py <ArcadeOutfits dir>
Per folder c<member>_<series>: the .arch named like the folder parses (ARCH header, node and texture tables), every
texture the .arch names is a PNG in the folder (or in <dir>/_shared, szpack.py dedupe; a packed .arch is read too), phys.json and coll.json load, coll.json has no missing_bones and no
collider with shape "error". Prints one line per bad folder and a total (plus icon.png count and index.json coverage)."""
import json
import os
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "..", "tools", "arcade"))
from szpack import read_bytes   # plain or packed (SZPK)

d = sys.argv[1]
folders = sorted(n for n in os.listdir(d) if n.startswith("c") and "_" in n and os.path.isdir(os.path.join(d, n)))
idx = json.load(open(os.path.join(d, "index.json"), encoding="utf-8")) if os.path.exists(os.path.join(d, "index.json")) else {}
tot = dict(folders=len(folders), ok=0, bad=0, textures=0, missing_textures=0, icons=0, unnamed_series=0)
for fo in folders:
    p = os.path.join(d, fo); errs = []
    try:
        b = read_bytes(os.path.join(p, fo + ".arch"))
        if b[:4] != b"ARCH": raise ValueError("not ARCH")
        o = 8; n = struct.unpack_from("<i", b, o)[0]; o += 4
        for _ in range(n): o += 1 + b[o] + 4 + 40
        nt = struct.unpack_from("<i", b, o)[0]; o += 4; tex = []
        for _ in range(nt): tex.append(b[o + 1:o + 1 + b[o]].decode()); o += 1 + b[o]
        miss = [t for t in tex if not os.path.exists(os.path.join(p, t)) and not os.path.exists(os.path.join(d, "_shared", t))]
        tot["textures"] += len(tex); tot["missing_textures"] += len(miss)
        if miss: errs.append("missing textures %s" % miss)
    except Exception as e:
        errs.append("arch: %r" % e)
    for j in ("phys.json", "coll.json"):
        try:
            v = json.load(open(os.path.join(p, j)))
            if j == "coll.json":
                if v.get("missing_bones"): errs.append("missing collider bones %s" % v["missing_bones"])
                bad = [c["name"] for c in v["colliders"] if c.get("shape") == "error"]
                if bad: errs.append("collider decode errors %s" % bad)
        except Exception as e:
            errs.append("%s: %r" % (j, e))
    tot["icons"] += os.path.exists(os.path.join(p, "icon.png"))
    tot["ok" if not errs else "bad"] += 1
    if errs: print(fo, "; ".join(errs))
ser = sorted({f.split("_", 1)[1] for f in folders})
tot["series"] = len(ser); tot["unnamed_series"] = sum(1 for s in ser if s not in idx)
print("TOTAL", tot)
