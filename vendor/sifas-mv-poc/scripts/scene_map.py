"""Inspect bundle containers, materials/shaders, the timeline bindings asset, and prefab hierarchies.
Usage: python -I scene_map.py <mv_dir>"""
import collections, json, os, sys
import UnityPy

root = sys.argv[1]
man = json.load(open(os.path.join(root, "manifest.json")))
shader_names = {}
mats = collections.defaultdict(set)
for a in man["assets"]:
    env = UnityPy.load(os.path.join(root, a["file"]))
    objs = {o.path_id: o for o in env.objects}
    ab = [o for o in env.objects if o.type.name == "AssetBundle"]
    cont = [k for k, _ in ab[0].read_typetree().get("m_Container", [])] if ab else []
    deps = ab[0].read_typetree().get("m_Dependencies", []) if ab else []
    if a["table"] in ("stage", "stage_effect", "shader") or (a["table"] == "member_model" and any(c.endswith(".prefab") for c in cont)):
        print(f"[{a['table']}] {a['asset_path']!r}: {sorted(set(cont))[:6]} deps={len(deps)}")
    for o in env.objects:
        if o.type.name == "Shader":
            tt = o.read_typetree()
            shader_names[(a["file"], o.path_id)] = tt["m_ParsedForm"]["m_Name"]
        if o.type.name == "Material":
            tt = o.read_typetree()
            props = tt["m_SavedProperties"]
            tex = [k for k, _ in props.get("m_TexEnvs", [])]
            fl = [k for k, _ in props.get("m_Floats", [])]
            col = [k for k, _ in props.get("m_Colors", [])]
            key = (a["table"], tt["m_Name"])
            mats[a["table"]].add((tt["m_Name"], tt["m_Shader"]["m_FileID"], tt["m_Shader"]["m_PathID"],
                                  ",".join(tex), ",".join(fl[:25]), ",".join(col), tt.get("m_ShaderKeywords", "")))
        if o.type.name == "MonoBehaviour":
            sc = o.read().m_Script.read()
            if sc.m_ClassName in ("TimelineBindings", "LiveTimelineBindings") or "bindings" in o.read_typetree().get("m_Name", "").lower():
                tt = o.read_typetree()
                print(f"\n== bindings asset {sc.m_Namespace}.{sc.m_ClassName}: keys={list(tt.keys())}")
                print(json.dumps(tt, default=str)[:3000])
print("\n== shaders:", sorted(set(shader_names.values())))
for t, ms in mats.items():
    print(f"\n== materials in {t} ({len(ms)})")
    for m in sorted(ms)[:14]:
        print("  ", m[0], "| shader pid", m[2], "| tex:", m[3], "| floats:", m[4][:200], "| colors:", m[5][:150], "| kw:", m[6])
