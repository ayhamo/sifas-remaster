"""Probe arcade models: BMT textures, MATE/TXTR lists, facial motion chunk/track summary. Read-only on raw/."""
import sys, struct, glob, os
sys.path.insert(0, "/t")
from pac_list import parse_arc
from bmar_dump import parse, chunks, parse_motion
from tex2png import decode
R = "/o/arcade/raw"
b = open(f"{R}/c01.pac/model.pac/mod_01_honoka.mdl", "rb").read()
parts = {tag: b[8+off:8+off+size] for tag, _n, off, size, _h in parse_arc(b[8:])}
bmt = parts["BMT"]
os.makedirs("/o/arcade/tex/bmt", exist_ok=True)
print([ (t,len(x)) for t,x in chunks(bmt)][:10], bmt[:64].hex()); import re
for tag, name, off, size, _h in []:
    t = bmt[off:off+size]
    w, h = struct.unpack_from("<HH", t, 8)
    print("BMT", name, w, h, t[0x10])
    try: decode(t).save(f"/o/arcade/tex/bmt/{name.replace('.btx','')}.png")
    except Exception as e: print("  fail", e)
for f in (f"{R}/c01.pac/model.pac/mod_01_honoka.mdl", f"{R}/d004/d004.pac/mod_01_honoka_004_snow.mdl"):
    m = parse(open(f, "rb").read())
    print(os.path.basename(f), "materials", m["materials"])
    print(" textures", m["textures"])
for f in sorted(glob.glob(f"{R}/c01.pac/motion.pac/mot_01_honoka_facial_0*.mot"))[:3] + [f"{R}/c01.pac/motion.pac/mot_01_honoka_facial_100_blink.mot"]:
    b = open(f, "rb").read()
    parts = {tag: b[8+off:8+off+size] for tag, _n, off, size, _h in parse_arc(b[8:])}
    print(os.path.basename(f), {k: len(v) for k, v in parts.items()}, [t for t, _ in chunks(parts["BMA"])])
    try:
        mo = parse_motion(b)
        print("  tracks", {k: {c: len(v) for c, v in t.items()} for k, t in mo["tracks"].items()})
    except Exception as e: print("  ", e)
