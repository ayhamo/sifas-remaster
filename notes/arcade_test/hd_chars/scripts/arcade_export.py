"""Export arcade (ll3) Honoka Snow halation (d004 model: outfit + body skin + hair + face + eyes) to glTF.

Outputs (under /o/arcade):
  arcade_d004_bind.glb      skinned, bind pose (T-pose), full node hierarchy, 8 influences (JOINTS_0/1, WEIGHTS_0/1)
  arcade_d004_posed.glb     static, CPU-skinned after turning arms/legs to the SIFAS rest-pose directions
                            (sifas/joints.json), face with the in-game default morph (index 0) at weight 1
  arcade_meshes.json        per-mesh counts, materials, colour + shadow-colour textures
Coordinates: arcade model space is Z-up, facing -Y; glTF = (x, z, -y) (Y-up, facing +Z like the SIFAS export).
Parents come from the NODE parent-name pointer (+0x08); +0x60 is not a parent index in these files.
Face morphs: BMT archive of 128x64 RGBA16F "vertex textures" (format 27), 2 texels per vertex: the face's extra16
attribute holds (u_pos, v_pos, u_nrm, v_nrm); texel A = position delta, texel B = normal delta.
Run: python -I arcade_export.py  (tools mounted at /t, this folder at /o)"""
import json
import os
import struct
import sys

import numpy as np

sys.path.insert(0, "/t")
sys.path.insert(0, "/o/scripts")
from bmar_dump import chunks, layout, local_matrix, parse  # noqa: E402
from glb import GLB  # noqa: E402
from pac_list import parse_arc  # noqa: E402

R = "/o/arcade/raw"
OUT = "/o/arcade"
C = np.array([[1, 0, 0, 0], [0, 0, 1, 0], [0, -1, 0, 0], [0, 0, 0, 1.0]])  # arcade Z-up -> glTF Y-up
TEX = {"c01": "tex/raw/c01.pac/model.pac/texture.texs", "d004": "tex/raw/d004/d004.pac/texture.texs"}


def tex_png(name):
    for d in TEX.values():
        if os.path.exists(f"{OUT}/{d}/{name}.png"):
            return f"{d}/{name}.png"
    return None


def sdw_for(col):
    cand = col.replace("_col_", "_sdw_") if "_col_" in col else {"honoka_body_01": "honoka_body_sdw"}.get(col)
    return tex_png(cand) if cand else None


def load(path):
    b = open(path, "rb").read()
    model = parse(b)
    parts = {t: b[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b[8:])}
    p = parts["BML"]
    cs = lambda o: p[o:p.index(b"\0", o)].decode("latin1") if o else None  # noqa: E731
    names, parents = [], []
    for tag, body in chunks(p):
        if tag == "NODE":
            n, par = struct.unpack_from("<QQ", body, 0)
            names.append(cs(n))
            parents.append(cs(par))
    idx = {n: i for i, n in enumerate(names)}
    for i, n in enumerate(model["nodes"]):
        n["parent"] = idx.get(parents[i], -1)
    return model, b, parts


def worlds(model, local):
    out = []
    for i, n in enumerate(model["nodes"]):
        if n["name"] == "bml_axisNode":
            out.append(np.eye(4))  # keep Z-up model space (the axis node only turns it Y-up)
        else:
            out.append(local[i] if n["parent"] < 0 else out[n["parent"]] @ local[i])
    return out


def morphs(b_mdl):
    parts = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}
    bmt = dict(chunks(parts["BMT"]))["BMT"]
    out = {}
    for _tag, name, off, size, _h in parse_arc(bmt):
        t = bmt[off:off + size]
        w, h = struct.unpack_from("<HH", t, 8)
        d0 = struct.unpack_from("<I", t, 0x18)[0]
        out[name] = np.frombuffer(t[d0:d0 + w * h * 8], np.float16).reshape(h, w, 4).astype(np.float32)
    return out


def read_mesh(m):
    lay = layout(m["fmt"], m["extra4"])
    vb = np.frombuffer(m["vb"], np.uint8).reshape(m["nvtx"], m["stride"])
    f = lambda off, dt, n: vb[:, off:off + n * np.dtype(dt).itemsize].copy().view(dt).astype(np.float64)  # noqa: E731
    d = {"pos": f(0, np.float32, 3)}
    if "normal" in lay:
        d["nrm"] = f(lay["normal"], np.float32, 3) if lay["normal_enc"] == "f32x3" else f(lay["normal"], np.float16, 3)
    if "uv0" in lay:
        d["uv"] = f(lay["uv0"], np.float32, 2) if lay["uv0_enc"] == "f32x2" else f(lay["uv0"], np.float16, 2)
    if "skin" in lay:
        o = lay["skin"]
        w = np.c_[f(o, np.float32, 4), f(o + 20, np.float32, 4)]
        j = np.c_[vb[:, o + 16:o + 20], vb[:, o + 36:o + 40]].astype(np.int64)
        d["skin"] = (j, w)
    if "extra16" in lay:
        d["extra"] = f(lay["extra16"], np.float32, 4)
    d["tris"] = np.frombuffer(m["ib"], np.uint16).reshape(-1, 3).astype(np.uint32)
    return d


def align(a, b):
    a, b = a / np.linalg.norm(a), b / np.linalg.norm(b)
    v, c = np.cross(a, b), float(a @ b)
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3)
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + k + k @ k * (1 / (1 + c))


def main():
    model, b_mdl, _ = load(f"{R}/d004/d004.pac/mod_01_honoka_004_snow.mdl")
    _, b_body, _ = load(f"{R}/c01.pac/model.pac/mod_01_honoka.mdl")
    mor = morphs(b_body)  # face morph textures live in the body model's BMT; d004 reuses the same face mesh
    names = [n["name"] for n in model["nodes"]]
    ni = {n: i for i, n in enumerate(names)}
    local = [np.array(local_matrix(n)) for n in model["nodes"]]
    bind_w = worlds(model, local)

    # --- pose: rotate limbs so bone directions match the SIFAS rest pose (glTF space -> arcade Z-up via C^-1)
    sj = json.load(open("/o/sifas/joints.json"))
    Ci = np.linalg.inv(C)[:3, :3]
    chains = []
    for side in ("Left", "Right"):
        chains += [(f"Bip001_{side}Arm", f"Bip001_{side}ForeArm", f"{side}Arm", f"{side}ForeArm"),
                   (f"Bip001_{side}ForeArm", f"Bip001_{side}Hand", f"{side}ForeArm", f"{side}Hand"),
                   (f"Bip001_{side}Hand", f"Bip001_{side}HandMiddle1", f"{side}Hand", f"{side}HandMiddle1"),
                   (f"Bip001_{side}UpLeg", f"Bip001_{side}Leg", f"{side}UpLeg", f"{side}Leg"),
                   (f"Bip001_{side}Leg", f"Bip001_{side}Foot", f"{side}Leg", f"{side}Foot")]
    pose_local = [m.copy() for m in local]
    for a, c, sa, sc in chains:
        w = worlds(model, pose_local)
        cur = w[ni[c]][:3, 3] - w[ni[a]][:3, 3]
        tgt = Ci @ (np.array(sj[sc]) - np.array(sj[sa]))
        Rm = np.eye(4)
        Rm[:3, :3] = align(cur, tgt)
        p = w[ni[a]][:3, 3]
        T, Ti = np.eye(4), np.eye(4)
        T[:3, 3], Ti[:3, 3] = p, -p
        new_w = T @ Rm @ Ti @ w[ni[a]]
        par = model["nodes"][ni[a]]["parent"]
        pose_local[ni[a]] = np.linalg.inv(w[par]) @ new_w
    pose_w = worlds(model, pose_local)
    pal_bind = [(node, np.array(inv)) for node, inv in model["palette"]]
    pal_pose = [pose_w[node] @ inv for node, inv in pal_bind]

    g_bind, g_pose = GLB(), GLB()
    # node hierarchy for the skinned bind file (axis node keeps its own rotation -> Y-up)
    gnode = []
    for i, n in enumerate(model["nodes"]):
        gnode.append(g_bind.node(n["name"], matrix=local[i]))
    for i, n in enumerate(model["nodes"]):
        kids = [gnode[k] for k, m in enumerate(model["nodes"]) if m["parent"] == i]
        if kids:
            g_bind.j["nodes"][gnode[i]]["children"] = kids
        if n["parent"] < 0:
            g_bind.j["scenes"][0]["nodes"].append(gnode[i])
    skin = g_bind.skin([gnode[node] for node, _ in pal_bind], [inv for _, inv in pal_bind])

    info = {}
    for node, mesh_i, mat_i in model["draws"]:
        m = model["meshes"][mesh_i]
        d = read_mesh(m)
        mname, tname = model["materials"][mat_i]
        col = tex_png(tname)
        mi_b = g_bind.material(mname, col)
        mi_p = g_pose.material(mname, col)
        for gg, mi in ((g_bind, mi_b), (g_pose, mi_p)):
            gg.j["materials"][mi]["extras"] = {"col": col, "sdw": sdw_for(tname)}
        pos, nrm = d["pos"].copy(), d.get("nrm")
        if "extra" in d and m["name"] == "Honoka_face":  # default expression (motion facial_000 sets morph 0 to 1)
            T = mor["Honoka_face_default"]
            ex = d["extra"]
            A = T[(ex[:, 1] * 64).astype(int), (ex[:, 0] * 128).astype(int), :3]
            B = T[(ex[:, 3] * 64).astype(int), (ex[:, 2] * 128).astype(int), :3]
            pos_morph, nrm_morph = pos + A, (nrm + B if nrm is not None else None)
        else:
            pos_morph, nrm_morph = pos, nrm
        rigid = "skin" not in d
        vh = np.c_[pos_morph, np.ones(len(pos))]
        if rigid:  # rigid meshes are stored relative to their node
            M = pose_w[node]
            P = (vh @ M.T)[:, :3]
            N = nrm_morph @ M[:3, :3].T if nrm_morph is not None else None
        else:
            j, w = d["skin"]
            mats = np.stack(pal_pose)  # (k,4,4)
            Ms = np.einsum("vi,vijk->vjk", w, mats[j])
            P = np.einsum("vjk,vk->vj", Ms, vh)[:, :3]
            N = np.einsum("vjk,vk->vj", Ms[:, :3, :3], nrm_morph) if nrm_morph is not None else None
        Pg = P @ C[:3, :3].T
        Ng = N @ C[:3, :3].T if N is not None else None
        tris = d["tris"]
        a, b, c = Pg[tris[:, 0]], Pg[tris[:, 1]], Pg[tris[:, 2]]
        flip = Ng is not None and (np.cross(b - a, c - a) * (Ng[tris[:, 0]] + Ng[tris[:, 1]] + Ng[tris[:, 2]])).sum() < 0
        if flip:
            tris = tris[:, ::-1]
        uv = d.get("uv")
        name = m["name"]
        g_pose.node(name, mesh=g_pose.mesh(name, Pg.astype(np.float32), None if Ng is None else Ng.astype(np.float32),
                                           uv, tris, mi_p), root=True)
        # bind file: raw (Z-up) vertices; skinned meshes use the skin, rigid ones hang under their node
        ext = {"morphs": sorted(mor) if name == "Honoka_face" else []}
        if rigid:
            mesh_id = g_bind.mesh(name, pos.astype(np.float32), nrm, uv, tris, mi_b, extras=ext)
            g_bind.j["nodes"][gnode[node]]["mesh"] = mesh_id
        else:
            jj, ww = d["skin"]
            mesh_id = g_bind.mesh(name, pos.astype(np.float32), nrm, uv, tris, mi_b, skin=(jj, ww.astype(np.float32)),
                                  extras=ext)
            g_bind.node(name + "_skinned", mesh=mesh_id, skin=skin, root=True)
        info[name] = {"vertices": int(m["nvtx"]), "triangles": int(len(tris)), "material": mname, "col": col,
                      "sdw": sdw_for(tname), "rigid": rigid, "winding_flipped": bool(flip),
                      "bbox": [Pg.min(0).round(4).tolist(), Pg.max(0).round(4).tolist()]}
        print(f"{name:26} {m['nvtx']:6} vtx {len(tris):6} tris rigid={rigid} flip={flip} "
              f"bbox {Pg.min(0).round(3)} {Pg.max(0).round(3)}  {col}")
    g_bind.save(f"{OUT}/arcade_d004_bind.glb")
    g_pose.save(f"{OUT}/arcade_d004_posed.glb")
    jp = {}
    for nm in ("Bip001_Head", "Bip001_Neck", "Bip001_Hips", "Bip001_LeftArm", "Bip001_LeftHand", "Bip001_LeftFoot",
               "Bip001_RightArm"):
        jp[nm] = (C[:3, :3] @ pose_w[ni[nm]][:3, 3]).tolist()
        print(nm, np.round(jp[nm], 3))
    json.dump({"joints": jp, "meshes": info}, open(f"{OUT}/arcade_meshes.json", "w"), indent=1)


if __name__ == "__main__":
    main()
