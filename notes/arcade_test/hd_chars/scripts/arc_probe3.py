import sys, struct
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
vb = np.frombuffer(face["vb"], np.uint8).reshape(face["nvtx"], face["stride"])
pos = vb[:, :12].copy().view(np.float32)
ex = vb[:, 44:60].copy().view(np.float32)
print("pos min/max", pos.min(0), pos.max(0))
tex = {}
for tag, name, off, size, _h in parse_arc(bmt):
    t = bmt[off:off+size]
    w, h = struct.unpack_from("<HH", t, 8)
    tex[name] = np.frombuffer(t[struct.unpack_from("<I", t, 0x18)[0]:][:w*h*8], np.float16).reshape(h, w, 4).astype(np.float32)
def fetch(T, u, v):
    return T[(v*64).astype(int), (u*128).astype(int)]
for n in ("Honoka_face_default", "Honoka_face_a", "Honoka_face_eye_Blink"):
    A = fetch(tex[n], ex[:, 0], ex[:, 1]); B = fetch(tex[n], ex[:, 2], ex[:, 3])
    print(n, "A[:3]", A[:3].round(4), "B[:3]", B[:3].round(4))
    print("  |A| max", np.abs(A[:, :3]).max(0).round(4), "nonzero A", (np.abs(A[:, :3]).sum(1) > 1e-4).sum(), "|B| max", np.abs(B[:, :3]).max(0).round(3), "Bn", np.linalg.norm(B[:, :3], axis=1)[:5].round(3))
nrm = vb[:, 12:20].copy().view(np.float16).astype(np.float32)
print("normals[:3]", nrm[:3])
node = [n for n in m["nodes"] if n["name"] == "Honoka_face"][0]; print("face node", node)
