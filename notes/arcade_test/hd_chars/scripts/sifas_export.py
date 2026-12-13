"""Export SIFAS ch0001 co0005 (costume bundle 793d) + ch0001 facial bundle (7b23) to glTF, bind pose, static.
Unity left-handed -> glTF: x -> -x. Skinned meshes are CPU-skinned to the prefab pose (sum w * W(bone) * bindpose).
The facial prefab root is placed at the model root (its Head_Face node already sits at head height in bind pose).
Outputs (under /o/sifas): sifas_ch0001_co0005.glb, tex/*.png, joints.json (world positions of every transform),
meshes.json (per-mesh counts, blend shape names). Read-only on the bundles.
Run: python -I sifas_export.py (in python:3.12-slim with UnityPy==1.10.18, numpy, Pillow)"""
import json
import os
import shutil
import sys

import numpy as np
import UnityPy

sys.path.insert(0, "/o/scripts")
from glb import GLB  # noqa: E402

S, O = "/s/member_model", "/o/sifas"
os.makedirs(f"{O}/tex", exist_ok=True)
env = UnityPy.load(f"{S}/793d.unity3d", f"{S}/7b23.unity3d")
F = np.diag([-1.0, 1, 1, 1])  # Unity -> glTF mirror


def qmat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


trs, parent, gname = {}, {}, {}
for o in env.objects:
    if o.type.name == "Transform":
        t = o.read()
        k = (o.assets_file.name, o.path_id)
        p, r, s = t.m_LocalPosition, t.m_LocalRotation, t.m_LocalScale
        m = np.eye(4)
        m[:3, :3] = qmat((r.X, r.Y, r.Z, r.W)) @ np.diag([s.X, s.Y, s.Z])
        m[:3, 3] = (p.X, p.Y, p.Z)
        trs[k] = m
        parent[k] = (t.m_Father.assets_file.name if t.m_Father.path_id else None, t.m_Father.path_id) if t.m_Father.path_id else None
        gname[k] = t.m_GameObject.read().m_Name
        if t.m_Father.path_id:
            parent[k] = (o.assets_file.name, t.m_Father.path_id)  # same-file parents in prefabs
world = {}


def W(k):
    if k not in world:
        world[k] = trs[k] if parent[k] is None else W(parent[k]) @ trs[k]
    return world[k]


joints = {}
for k in trs:
    w = F @ W(k) @ F
    joints.setdefault(gname[k], w[:3, 3].tolist())
    joints.setdefault("_rot_" + gname[k], w[:3, :3].tolist())


def tex_for(matname):
    # facial meshes use ch0001_co0000_head (texture lives in another bundle); the costume head atlas has the same face
    n = "ch0001_co0005_head" if matname.endswith("_head") else "ch0001_co0005_body"
    return n


# textures from the costume bundle
for o in env.objects:
    if o.type.name == "Texture2D":
        d = o.read()
        if d.m_Name.startswith("ch0001_co0005"):
            d.image.save(f"{O}/tex/{d.m_Name}.png")

g = GLB()
info = {}
for o in env.objects:
    if o.type.name not in ("SkinnedMeshRenderer", "MeshRenderer"):
        continue
    r = o.read()
    go = r.m_GameObject.read()
    if go.m_Name.startswith(("Shadow", "foot_shadow")):
        continue
    k = (o.assets_file.name, go.m_Transform.path_id)
    if o.type.name == "SkinnedMeshRenderer":
        mesh = r.m_Mesh.read()
        bones = [(b.assets_file.name if hasattr(b, "assets_file") else o.assets_file.name, b.path_id) for b in r.m_Bones]
        bones = [(o.assets_file.name, b.path_id) for b in r.m_Bones]
    else:
        mf = [c.component for c in go.m_Component if c.component.type.name == "MeshFilter"][0].read()
        mesh = mf.m_Mesh.read()
        bones = []
    mat = r.m_Materials[0].read().m_Name if r.m_Materials else "none"
    n = mesh.m_VertexCount
    v = np.asarray(mesh.m_Vertices, np.float64).reshape(n, -1)[:, :3]
    nr = np.asarray(mesh.m_Normals, np.float64).reshape(n, -1)[:, :3] if mesh.m_Normals else None
    uv = np.asarray(mesh.m_UV0, np.float64).reshape(n, -1)[:, :2]
    idx = np.asarray(mesh.m_Indices, np.uint32).reshape(-1, 3)
    vh = np.c_[v, np.ones(n)]
    if bones and mesh.m_Skin:
        bp = [np.array([[m[f"e{i}{j}"] for j in range(4)] for i in range(4)]) if not hasattr(m, "M") else np.asarray(m.M, np.float64).reshape(4, 4)
              for m in mesh.m_BindPose]
        pal = [W(b) @ bp[i] for i, b in enumerate(bones)]
        out, on = np.zeros((n, 3)), np.zeros((n, 3))
        for vi, bw in enumerate(mesh.m_Skin):
            M = sum(wt * pal[bi] for wt, bi in zip(bw.weight, bw.boneIndex) if wt)
            out[vi] = (M @ vh[vi])[:3]
            if nr is not None:
                on[vi] = M[:3, :3] @ nr[vi]
        v, nr = out, (on if nr is not None else None)
    else:
        M = W(k)
        v = (vh @ M.T)[:, :3]
        if nr is not None:
            nr = nr @ M[:3, :3].T
    v[:, 0] *= -1
    if nr is not None:
        nr[:, 0] *= -1
    # winding: keep the order whose geometric normals agree with the vertex normals
    a, b, c = v[idx[:, 0]], v[idx[:, 1]], v[idx[:, 2]]
    gn = np.cross(b - a, c - a)
    if nr is not None and (gn * (nr[idx[:, 0]] + nr[idx[:, 1]] + nr[idx[:, 2]])).sum() < 0:
        idx = idx[:, ::-1]
    uv = np.c_[uv[:, 0], 1 - uv[:, 1]]
    shapes = [c.name for c in mesh.m_Shapes.channels] if mesh.m_Shapes and getattr(mesh.m_Shapes, "channels", None) else []
    tex = tex_for(mat)
    mi = g.material(tex, f"tex/{tex}.png")
    name = go.m_Name
    g.node(name, mesh=g.mesh(name, v.astype(np.float32), None if nr is None else nr.astype(np.float32),
                             uv.astype(np.float32), idx, mi, extras={"blendshapes": shapes, "unity_material": mat}),
           root=True)
    info[name] = {"vertices": n, "triangles": int(len(idx)), "material": mat, "texture": tex, "blendshapes": shapes,
                  "bones": len(bones), "bbox": [v.min(0).round(4).tolist(), v.max(0).round(4).tolist()]}
    print(name, n, len(idx), mat, len(shapes), "bbox", v.min(0).round(3), v.max(0).round(3))
g.save(f"{O}/sifas_ch0001_co0005.glb")
json.dump(joints, open(f"{O}/joints.json", "w"), indent=0)
json.dump(info, open(f"{O}/meshes.json", "w"), indent=1)
for j in ("Hips", "Head", "Neck", "LeftArm", "LeftForeArm", "LeftHand", "LeftUpLeg", "LeftFoot", "Head_Face"):
    print(j, np.round(joints.get(j, [0, 0, 0]), 3))
