# Fur meshes of an outfit pack: vertex format, extra4 (the per-vertex TEXCOORD2.x the fur_simple VS reads as the shell
# height h), the distinct h values and how the mesh's vertices split over them (shells baked into the mesh or not).
# and the .mad passes of the mesh's material. usage: fur_probe.py c01 d004
import sys, struct, collections
import numpy as np
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts"))
sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from arclib import G, tree
from bmar_dump import parse, layout
from madlib import parse_mad
cc, od = sys.argv[1], sys.argv[2]
import os
F = [f for f in (f"{G}/chr/{cc}/{od}/{od}.pac", f"{G}/chr/{cc}/{od}.pac") if os.path.exists(f)][0]
T = tree(open(F, "rb").read())
mads = {}
for p, m, n, d in T:
    if m[:4] == b"mad\0":
        mads.update({mt["name"]: mt for mt in parse_mad(d)})
for p, m, n, d in T:
    if m[:7] != b"BMAR104":
        continue
    model = parse(d)
    mats = model["materials"]
    for node, mi, mat in model["draws"]:
        me = model["meshes"][mi]
        lay = layout(me["fmt"], me["extra4"])
        name = mats[mat][0] if mat < len(mats) else "?"
        if me["extra4"] == 0 and "fur" not in me["name"].lower() and "B_mt" not in name:
            continue
        vb = np.frombuffer(me["vb"], np.uint8).reshape(me["nvtx"], me["stride"])
        line = f"{p} mesh {me['name']} mat {name} fmt {me['fmt']:#x} extra4 {me['extra4']} nvtx {me['nvtx']} ntri {me['nidx']//3} stride {me['stride']}"
        if me["extra4"]:
            h = vb[:, me["stride"] - 4 * me["extra4"]:me["stride"] - 4 * me["extra4"] + 4].copy().view(np.float32)[:, 0]
            c = collections.Counter(np.round(h, 4).tolist())
            line += f" | h values {len(c)}: " + ", ".join(f"{k}:{v}" for k, v in sorted(c.items())[:16])
        print(line)
        for ps in (mads[name]["passes"] if name in mads else []):   # the .mad passes (shader, textures + address record, params)
            print("   pass", ps["sh"], [(t[0], t[1], t[2]) for t in ps["tex"]], [(q[0], [round(v, 4) for v in q[1]]) for q in ps["prm"]])
