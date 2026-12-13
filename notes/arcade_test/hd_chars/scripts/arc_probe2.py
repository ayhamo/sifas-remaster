import sys, struct, os
import numpy as np
sys.path.insert(0, "/t")
from pac_list import parse_arc
from bmar_dump import chunks, parse
R = "/o/arcade/raw"
b = open(f"{R}/c01.pac/model.pac/mod_01_honoka.mdl", "rb").read()
parts = {tag: b[8+off:8+off+size] for tag, _n, off, size, _h in parse_arc(b[8:])}
bmt = dict(chunks(parts["BMT"]))["BMT"]
m = parse(b)
face = [x for x in m["meshes"] if x["name"] == "Honoka_face"][0]
print("face nvtx", face["nvtx"], "stride", face["stride"])
vb = np.frombuffer(face["vb"], np.uint8).reshape(face["nvtx"], face["stride"])
# extra16 offset: pos12 + normal(f16x4 8) + color4 + uv0 f16 4? fmt 10480429: 1,8,0x20,0x400,0x80000,0x400000,0x10000000
ex = vb[:, 12+8+4+4+8+8:12+8+4+4+8+8+16].copy().view(np.float32)
print("extra16 first rows", ex[:5], "min", ex.min(0), "max", ex.max(0))
for tag, name, off, size, _h in parse_arc(bmt):
    t = bmt[off:off+size]
    w, h = struct.unpack_from("<HH", t, 8)
    d = np.frombuffer(t[struct.unpack_from("<I", t, 0x18)[0]:][:w*h*8], np.float16).reshape(-1, 4).astype(np.float32)
    nz = np.nonzero(np.abs(d).sum(1) > 1e-5)[0]
    print(name, w, h, t[0x10], "nonzero texels", len(nz), "range", nz.min() if len(nz) else -1, nz.max() if len(nz) else -1, "absmax", np.abs(d).max(0).round(4))
