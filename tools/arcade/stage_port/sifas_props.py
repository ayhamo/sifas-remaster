"""Extract the static props of a SIFAS stage-effect bundle for sifas_stage.py (PROPS): every MeshRenderer with its mesh
baked into world space (Unity coordinates), grouped by material.

Writes OUT_DIR/props.json = {material name: {"shader", "keywords", "tex" (main texture name), "tint" (colour), "render_queue",
"objects": [GameObject paths], "active": [initial activeInHierarchy], "V","N","U0","U1","I"}} and the textures as PNG
(OUT_DIR/tex/). Skinned meshes and particle systems are skipped (listed in props.json "_skipped").

usage (Docker, current UnityPy): python -I sifas_props.py MV_DIR OUT_DIR
"""
import glob, json, math, os, sys
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

mv, out = sys.argv[1], sys.argv[2]
os.makedirs(os.path.join(out, "tex"), exist_ok=True)
env = UnityPy.load(glob.glob(os.path.join(mv, "stage_effect", "*"))[0])
objs = {o.path_id: o for o in env.objects}
tt = {}


def T(pid):
    if pid not in tt:
        tt[pid] = objs[pid].read_typetree()
    return tt[pid]


def qmul(a, b):
    ax, ay, az, aw = a; bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def qrot(q, v):
    x, y, z, w = q
    m = ((1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)),
         (2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)),
         (2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)))
    return tuple(sum(m[r][c] * v[c] for c in range(3)) for r in range(3))


# transform of each Transform path id -> (parent pid, local pos, rot, scale, go pid)
trs, by_go = {}, {}
for o in env.objects:
    if o.type.name in ("Transform", "RectTransform"):
        d = T(o.path_id)
        trs[o.path_id] = d
        by_go[d["m_GameObject"]["m_PathID"]] = o.path_id


def world(tpid):
    """-> list of (pos, rot, scale) from this transform up to the root."""
    chain = []
    while tpid:
        d = trs[tpid]
        chain.append(d); tpid = d["m_Father"]["m_PathID"]
    return chain


def to_world(chain, v):
    for d in chain:                      # child first: scale, rotate, translate, then the parent's
        s = d["m_LocalScale"]; r = d["m_LocalRotation"]; p = d["m_LocalPosition"]
        v = (v[0] * s["x"], v[1] * s["y"], v[2] * s["z"])
        v = qrot((r["x"], r["y"], r["z"], r["w"]), v)
        v = (v[0] + p["x"], v[1] + p["y"], v[2] + p["z"])
    return v


def dir_world(chain, n):
    for d in chain:
        s = d["m_LocalScale"]; r = d["m_LocalRotation"]
        n = (n[0] / (s["x"] or 1e-6), n[1] / (s["y"] or 1e-6), n[2] / (s["z"] or 1e-6))
        n = qrot((r["x"], r["y"], r["z"], r["w"]), n)
    l = math.sqrt(sum(c * c for c in n)) or 1.0
    return tuple(c / l for c in n)


def path_and_active(go_pid):
    names, active = [], True
    t = by_go.get(go_pid)
    while t:
        g = T(trs[t]["m_GameObject"]["m_PathID"])
        names.append(g["m_Name"]); active = active and bool(g["m_IsActive"])
        t = trs[t]["m_Father"]["m_PathID"]
    return "/".join(reversed(names)), active


tex_names = {o.path_id: o for o in env.objects if o.type.name == "Texture2D"}
shaders = {}
for f in glob.glob(os.path.join(mv, "shader", "*")):
    for o in UnityPy.load(f).objects:
        if o.type.name == "Shader":
            try:
                shaders[o.path_id] = o.read().m_ParsedForm.m_Name
            except Exception:
                pass
saved_tex = set()
groups, skipped = {}, []
for o in env.objects:
    if o.type.name == "SkinnedMeshRenderer" or o.type.name == "ParticleSystemRenderer":
        skipped.append((o.type.name, path_and_active(T(o.path_id)["m_GameObject"]["m_PathID"])[0])); continue
    if o.type.name != "MeshRenderer":
        continue
    r = T(o.path_id); go = r["m_GameObject"]["m_PathID"]
    path, active = path_and_active(go)
    comps = [c["component"]["m_PathID"] for c in T(go)["m_Component"]]
    mf = [c for c in comps if c in objs and objs[c].type.name == "MeshFilter"]
    if not mf:
        continue
    mpid = T(mf[0])["m_Mesh"]["m_PathID"]
    if mpid not in objs:
        skipped.append(("no mesh", path)); continue
    md = objs[mpid].read(); h = MeshHandler(md); h.process()
    tris = h.get_triangles()
    chain = world(by_go[go])
    for k, sub in enumerate(tris):
        if k >= len(r["m_Materials"]):
            break
        mat_pid = r["m_Materials"][k]["m_PathID"]
        if mat_pid not in objs:
            continue
        m = T(mat_pid); props = m["m_SavedProperties"]
        texs = {kk: v["m_Texture"]["m_PathID"] for kk, v in props["m_TexEnvs"]}
        main = texs.get("_MainTex") or next((v for v in texs.values() if v in tex_names), 0)
        tname = None
        if main in tex_names:
            t = tex_names[main].read(); tname = t.m_Name
            if tname not in saved_tex:
                t.image.save(os.path.join(out, "tex", tname + ".png")); saved_tex.add(tname)
        g = groups.setdefault(m["m_Name"], {"shader": shaders.get(m["m_Shader"]["m_PathID"], str(m["m_Shader"]["m_PathID"])),
                                            "keywords": m.get("m_ShaderKeywords", ""), "tex": tname,
                                            "tint": {kk: [round(x, 3) for x in v.values()] for kk, v in props["m_Colors"]
                                                     if kk in ("_Color", "_TintColor", "_MainColor", "_EmissiveColor")},
                                            "render_queue": m.get("m_CustomRenderQueue"), "objects": [], "active": [],
                                            "V": [], "N": [], "U0": [], "U1": [], "I": []})
        g["objects"].append(path); g["active"].append(active)
        used = sorted({i for t3 in sub for i in t3}); base = len(g["V"]); remap = {u: base + n for n, u in enumerate(used)}
        U = h.m_UV0 or [(0.0, 0.0)] * len(h.m_Vertices); U1 = h.m_UV1 or [(0.0, 0.0)] * len(h.m_Vertices); N = h.m_Normals or [(0.0, 1.0, 0.0)] * len(h.m_Vertices)
        for i in used:
            g["V"].append([round(c, 4) for c in to_world(chain, h.m_Vertices[i][:3])])
            g["N"].append([round(c, 4) for c in dir_world(chain, N[i][:3])])
            g["U0"].append([round(c, 5) for c in U[i][:2]])
            g["U1"].append([round(c, 5) for c in U1[i][:2]])
        g["I"] += [[remap[a], remap[b], remap[c]] for a, b, c in sub]
groups["_skipped"] = skipped
json.dump(groups, open(os.path.join(out, "props.json"), "w"))
for k, g in sorted(groups.items(), key=lambda kv: -len(kv[1]["V"]) if kv[0] != "_skipped" else 0):
    if k == "_skipped":
        continue
    xs = [v[0] for v in g["V"]]; ys = [v[1] for v in g["V"]]; zs = [v[2] for v in g["V"]]
    print("%-34s %-38s tex %-26s v %5d objs %3d active %3d  x %.0f..%.0f y %.0f..%.0f z %.0f..%.0f" % (
        k, g["shader"][-38:], g["tex"], len(g["V"]), len(g["objects"]), sum(g["active"]),
        min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)))
print("skipped", len(skipped), skipped[:20])
