"""Extract a SIFAS stage bundle for sifas_stage.py: mesh "ground" (ground.json), every texture (PNG) and materials.json
= per sub-mesh: material name, textures by slot (_MainTex, _EmissiveTex, _Cube), emissive colour / intensity, cutoff,
keywords, plus UV / position ranges (tiled UVs -> the slot needs its own repeat-wrapped texture, no atlas).

usage (Docker, current UnityPy): python -I sifas_extract.py MV_DIR OUT_DIR
"""
import glob, json, os, sys
import UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

mv, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
env = UnityPy.load(glob.glob(os.path.join(mv, "stage", "*"))[0])
by_id = {o.path_id: o for o in env.objects if o.type.name == "Texture2D"}   # FileIDs point into the sibling file: match by type
mats, mesh, renderer = {}, None, None
for o in env.objects:
    t = o.type.name
    if t == "Texture2D":
        d = o.read(); d.image.save(os.path.join(out, d.m_Name + ".png"))
    elif t == "Material":
        d = o.read_typetree(); p = d["m_SavedProperties"]
        tex = {}
        for k, v in p["m_TexEnvs"]:
            pid = v["m_Texture"]["m_PathID"]
            if pid and pid in by_id:
                tex[k] = by_id[pid].read().m_Name
        mats[o.path_id] = {"name": d["m_Name"], "keywords": d.get("m_ShaderKeywords", ""), "tex": tex,
                           "colors": {k: [round(x, 4) for x in v.values()] for k, v in p["m_Colors"]},
                           "floats": {k: round(v, 4) for k, v in p["m_Floats"]}}
    elif t == "Mesh" and mesh is None:
        d = o.read(); h = MeshHandler(d); h.process()
        mesh = {"name": d.m_Name, "V": h.m_Vertices, "N": h.m_Normals, "T": h.m_Tangents, "C": h.m_Colors,
                "U0": h.m_UV0, "U1": h.m_UV1, "I": h.get_triangles()}
    elif t == "MeshRenderer":
        renderer = o.read_typetree()
json.dump({k: mesh[k] for k in ("V", "N", "T", "C", "U0", "U1", "I")}, open(os.path.join(out, "ground.json"), "w"))

V, U = mesh["V"], mesh["U0"]
subs = []
for k, tris in enumerate(mesh["I"]):
    vs = sorted({i for t in tris for i in t})
    rng = lambda arr, c: [round(min(arr[i][c] for i in vs), 2), round(max(arr[i][c] for i in vs), 2)]
    m = mats.get(renderer["m_Materials"][k]["m_PathID"], {}) if renderer and k < len(renderer["m_Materials"]) else {}
    u, v = rng(U, 0), rng(U, 1)
    subs.append({"sub": k, "tris": len(tris), "material": m.get("name"), "tex": m.get("tex", {}),
                 "emissive": m.get("colors", {}).get("_EmissiveColor"), "emissive_intensity":
                 m.get("floats", {}).get("_EmissiveIntensity"), "cutoff": m.get("floats", {}).get("_Cutoff"),
                 "keywords": m.get("keywords"), "uv": [u, v], "tiled": u[0] < -0.01 or u[1] > 1.01 or v[0] < -0.01 or
                 v[1] > 1.01, "x": rng(V, 0), "y": rng(V, 1), "z": rng(V, 2)})
json.dump({"mesh": mesh["name"], "vertices": len(V), "lm_scale_offset": list(renderer["m_LightmapTilingOffset"].values()) if renderer else None, "submeshes": subs, "materials": list(mats.values())},
          open(os.path.join(out, "materials.json"), "w"), indent=1)
for s in subs:
    print(s["sub"], s["material"], s["tris"], "tiled" if s["tiled"] else "", s["tex"], "uv", s["uv"], "y", s["y"])
