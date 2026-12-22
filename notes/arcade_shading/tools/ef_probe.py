# The *_ef meshes of every outfit pack (mesh name ending _ef or material ending _ef_mt): which outfits, the mesh, node,
# material, its .mad passes (shader, textures, params) and mad state. usage: ef_probe.py [cNN dNNN]
import sys, os, glob, struct
import numpy as np
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts"))
sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
from arclib import G, tree
from madlib import parse_mad
from bmar_dump import parse
packs = [f"{G}/chr/{sys.argv[1]}/{sys.argv[2]}/{sys.argv[2]}.pac"] if len(sys.argv) > 2 else sorted(glob.glob(f"{G}/chr/c*/d*/d*.pac"))
for f in packs:
    t = tree(open(f, "rb").read())
    mads = {}
    for p, m, n, d in t:
        if m[:4] == b"mad\0":
            omat = struct.unpack_from("<I", d, 0x18)[0]
            for i, mt in enumerate(parse_mad(d)):
                r = d[omat + 0x60 * i: omat + 0x60 * (i + 1)]
                mads[mt["name"]] = (mt, r)
    for p, m, n, d in t:
        if m[:7] != b"BMAR104":
            continue
        model = parse(d)
        for node, mi, mat in model["draws"]:
            me = model["meshes"][mi]; mn = model["materials"][mat][0]
            if not (me["name"].endswith("_ef") or mn.endswith("_ef_mt")):
                continue
            pos = np.frombuffer(me["vb"], np.uint8).reshape(me["nvtx"], me["stride"])[:, :12].copy().view(np.float32)
            print(os.path.basename(f), p, "mesh", me["name"], "node", model["nodes"][node]["name"], "mat", mn, "tex", model["materials"][mat][1],
                  "nvtx", me["nvtx"], "fmt", hex(me["fmt"]), "bbox", np.round(pos.min(0), 3).tolist(), np.round(pos.max(0), 3).tolist())
            if mn in mads:
                mt, r = mads[mn]
                m8, mc, v10 = struct.unpack_from("<III", r, 8)
                print("   mad m8", hex(m8), "mC", hex(mc), "v10", hex(v10), "b1c", r[0x1c:0x20].hex(), "type", r[0x28])
                for ps in mt["passes"]:
                    print("   pass", ps["sh"], ps["raw"])
                    for x in ps["tex"]: print("      tex", x)
                    for q in ps["prm"]: print("      prm", q[0], [round(v, 4) for v in q[1]], q[2])
