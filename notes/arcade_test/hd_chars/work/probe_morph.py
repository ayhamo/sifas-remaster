import sys; sys.path[:0] = ["/o/work/deps", "/t", "/dc", "/o/scripts"]
import numpy as np
import export_arc as E
from arcade_export import morphs, read_mesh
from bmar_dump import parse
_n, mdl = E.find("/g/chr/c01/c01.pac", "mdl")
_n, d4 = E.find("/g/chr/c01/d004/d004.pac", "mdl")
mor = morphs(mdl)
m = parse(d4)
face = next(x for x in m["meshes"] if x["name"] == "Honoka_face")
d = read_mesh(face); ex = d["extra"]; P = d["pos"]
print("face verts", len(P), "z range", P[:,2].min(), P[:,2].max())
z = P[:, 2]; zc = np.percentile(z, [33, 66])
reg = {"low(mouth)": z < zc[0], "mid(eyes)": (z >= zc[0]) & (z < zc[1]), "high(brow)": z >= zc[1]}
for name, T in mor.items():
    A = T[(ex[:, 1] * 64).astype(int), (ex[:, 0] * 128).astype(int), :3]
    mag = np.linalg.norm(A, axis=1)
    print(f"{name:40}", " ".join(f"{k}={mag[v].max()*1000:6.2f}mm" for k, v in reg.items()))
# compare a vs default on brow
