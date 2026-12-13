"""Flat-shaded preview of exported OBJ meshes. Usage: python -I preview.py <out_png> <obj>..."""
import sys
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from mpl_toolkits.mplot3d.art3d import Poly3DCollection

out, objs = sys.argv[1], sys.argv[2:]
fig = plt.figure(figsize=(9, 9))
views = [(0, -90), (0, 0)]
allv = []
meshes = []
for path in objs:
    v, f = [], []
    for line in open(path):
        if line.startswith("v "):
            v.append([float(x) for x in line.split()[1:4]])
        elif line.startswith("f "):
            f.append([int(t.split("/")[0]) - 1 for t in line.split()[1:4]])
    v, f = np.array(v), np.array(f)
    meshes.append((v, f))
    allv.append(v)
allv = np.vstack(allv)
lo, hi = allv.min(0), allv.max(0)
c, r = (lo + hi) / 2, (hi - lo).max() / 2
light = np.array([0.3, 0.5, 1.0]); light /= np.linalg.norm(light)
for i, (elev, azim) in enumerate(views):
    ax = fig.add_subplot(1, 2, i + 1, projection="3d")
    for v, f in meshes:
        # Unity is Y-up, left-handed: show as x, z, y
        P = v[:, [0, 2, 1]] * np.array([-1, 1, 1])
        tri = P[f]
        n = np.cross(tri[:, 1] - tri[:, 0], tri[:, 2] - tri[:, 0])
        n /= np.linalg.norm(n, axis=1, keepdims=True) + 1e-9
        shade = 0.35 + 0.65 * np.abs(n @ light)
        col = np.stack([shade * 0.85, shade * 0.88, shade * 0.95, np.ones_like(shade)], 1)
        ax.add_collection3d(Poly3DCollection(tri, facecolors=col, edgecolors="none"))
    cc = c[[0, 2, 1]] * np.array([-1, 1, 1])
    ax.set_xlim(cc[0] - r, cc[0] + r); ax.set_ylim(cc[1] - r, cc[1] + r); ax.set_zlim(cc[2] - r, cc[2] + r)
    ax.view_init(elev=elev, azim=azim); ax.set_axis_off()
fig.suptitle("SIFAS member model export (bind pose, untextured)")
plt.tight_layout(); plt.savefig(out, dpi=110)
print("saved", out, allv.shape)
