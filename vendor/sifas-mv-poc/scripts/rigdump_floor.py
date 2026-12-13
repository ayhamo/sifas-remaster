"""Floor heights for meshes the player cannot read at runtime (bundle meshes are not readable): read the vertices with
UnityPy from the stage / stage_effect bundles, place them with the world matrix the player dumped (stage_sifas_*.json),
check them against the player's own renderer bounds, then cast vertical rays on the same grid as RigDump's floor map.
  python -I rigdump_floor.py <stage json> <bundle> [<bundle> ...]  -> <stage json>.floor_offline.json next to it"""
import json, sys, math
import numpy as np
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

STAGE, BUNDLES = sys.argv[1], sys.argv[2:]
st = json.load(open(STAGE, encoding="utf-8"))
objs = [o for o in st["objects"] if o.get("renderer") == "MeshRenderer" and o.get("mesh")]

meshes = {}
for b in BUNDLES:
    env = UnityPy.load(b)
    for ob in env.objects:
        if ob.type.name != "Mesh": continue
        m = ob.read()
        try:
            h = MeshHandler(m); h.process()
            v = np.array(h.m_Vertices, dtype=np.float64).reshape(-1, 3)
            tris = []
            for i in range(len(m.m_SubMeshes)):
                t = h.get_triangles()[i] if hasattr(h, "get_triangles") else None
                if t is not None: tris.extend(t)
            meshes.setdefault(m.m_Name, []).append((v, np.array(tris, dtype=np.int64).reshape(-1, 3), b))
        except Exception as e:
            meshes.setdefault(m.m_Name, []).append((None, None, "%s: %s" % (b, e)))

def world_matrix(o):
    p = np.array(o["world"]["position"]); x, y, z, w = o["world"]["rotation"]; s = np.array(o["world"]["scale"])
    R = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                  [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                  [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    return R * s, p          # lossy scale on the columns (no shear assumed; checked against the bounds below)

xs = np.arange(-10, 10.001, 0.25); zs = np.arange(-10, 10.001, 0.25)
GX, GZ = np.meshgrid(xs, zs, indexing="ij"); GX, GZ = GX.ravel(), GZ.ravel()
out = {"source": "UnityPy %s mesh vertices from %s, placed with the player's dumped world TRS" % (UnityPy.__version__, ", ".join(b.split("/")[-1] for b in BUNDLES)),
       "grid": "x, z from -10 to 10 m step 0.25 (same as the runtime floor_map)", "objects": []}
for o in objs:
    cands = meshes.get(o["mesh"], [])
    rec = {"path": o["path"], "mesh": o["mesh"], "visible_frac": o.get("visible_frac"), "moved_max_m": o.get("moved_max_m")}
    if not cands: rec["status"] = "mesh not found in the bundles"; out["objects"].append(rec); continue
    M, P = world_matrix(o); best = None
    for v, t, src in cands:
        if v is None: continue
        for flip in (1, -1):                       # verify the vertex convention against the player's bounds instead of assuming it
            vv = v * np.array([flip, 1, 1]); W = vv @ M.T + P
            err = float(np.max(np.abs(np.concatenate([W.min(0) - o["bounds_min"], W.max(0) - o["bounds_max"]]))))
            if best is None or err < best[0]: best = (err, flip, W, t, src)
    if best is None: rec["status"] = "mesh unreadable offline: " + str(cands[0][2]); out["objects"].append(rec); continue
    err, flip, W, T, src = best
    rec.update({"bounds_match_err_m": err, "x_flip": flip == -1, "vertices": len(W), "triangles": len(T)})
    if err > 0.01: rec["status"] = "placement does not reproduce the player's bounds (err %.3f m): not used" % err; out["objects"].append(rec); continue
    # vertical rays: for every triangle whose XZ box overlaps the grid, barycentric y at the grid points inside it
    A, B, C = W[T[:, 0]], W[T[:, 1]], W[T[:, 2]]
    keep = (np.maximum.reduce([A[:, 0], B[:, 0], C[:, 0]]) >= -10) & (np.minimum.reduce([A[:, 0], B[:, 0], C[:, 0]]) <= 10) & \
           (np.maximum.reduce([A[:, 2], B[:, 2], C[:, 2]]) >= -10) & (np.minimum.reduce([A[:, 2], B[:, 2], C[:, 2]]) <= 10)
    A, B, C = A[keep], B[keep], C[keep]
    hits = {}
    for a, b, c in zip(A, B, C):
        x0, x1 = min(a[0], b[0], c[0]), max(a[0], b[0], c[0]); z0, z1 = min(a[2], b[2], c[2]), max(a[2], b[2], c[2])
        sel = np.nonzero((GX >= x0) & (GX <= x1) & (GZ >= z0) & (GZ <= z1))[0]
        if len(sel) == 0: continue
        d = (b[2] - c[2]) * (a[0] - c[0]) + (c[0] - b[0]) * (a[2] - c[2])
        if abs(d) < 1e-12: continue
        l1 = ((b[2] - c[2]) * (GX[sel] - c[0]) + (c[0] - b[0]) * (GZ[sel] - c[2])) / d
        l2 = ((c[2] - a[2]) * (GX[sel] - c[0]) + (a[0] - c[0]) * (GZ[sel] - c[2])) / d
        l3 = 1 - l1 - l2; ins = (l1 >= -1e-9) & (l2 >= -1e-9) & (l3 >= -1e-9)
        for i, y in zip(sel[ins], (l1 * a[1] + l2 * b[1] + l3 * c[1])[ins]): hits.setdefault(int(i), []).append(float(y))
    rec["status"] = "ok"
    rec["cells"] = [[float(GX[i]), float(GZ[i]), sorted(set(round(y, 5) for y in ys), reverse=True)] for i, ys in sorted(hits.items())]
    out["objects"].append(rec)
json.dump(out, open(STAGE.replace(".json", ".floor_offline.json"), "w"), indent=1)
for r in out["objects"]:
    print("%-80s %s %s" % (r["path"][-80:], r.get("status"), "" if "cells" not in r else "%d cells, err %.4f m" % (len(r["cells"]), r["bounds_match_err_m"])))
