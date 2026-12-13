"""Probe: (1) can the game's GLES3 shader source be extracted? (2) what do facial clips animate?
Usage: python -I probe_face_shader.py <mv_dir> <out_dir>"""
import collections, json, os, sys
import UnityPy

root, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)
man = json.load(open(os.path.join(root, "manifest.json")))
face_bind = collections.Counter()
for a in man["assets"]:
    env = UnityPy.load(os.path.join(root, a["file"]))
    for o in env.objects:
        if o.type.name == "Shader":
            sh = o.read()
            name = o.read_typetree()["m_ParsedForm"]["m_Name"]
            try:
                text = sh.export()
                fn = os.path.join(out, name.replace("/", "_") + ".shader.txt")
                open(fn, "w", encoding="utf-8").write(text)
                print(f"shader {name}: exported {len(text):,} chars, has GLSL: {'#version 300 es' in text}")
            except Exception as e:
                print(f"shader {name}: export failed {type(e).__name__}: {e}")
        elif o.type.name == "AnimationClip" and a["table"] == "member_model":
            t = o.read_typetree()
            if "LiveFacial" in t["m_Name"]:
                for b in t["m_ClipBindingConstant"]["genericBindings"]:
                    face_bind[(b["typeID"], b["attribute"], b["customType"])] += 1
        elif o.type.name == "MonoBehaviour" and a["table"] == "member_model":
            sc = o.read().m_Script.read()
            if sc.m_ClassName in ("MemberFace", "MemberFacialAnimationDataTable"):
                tt = o.read_typetree()
                s = json.dumps(tt, default=str)
                print(f"{sc.m_ClassName}: {s[:700]}")
                break
print("facial clip bindings (typeID, attribute, customType) -> count:", dict(face_bind.most_common(12)))
