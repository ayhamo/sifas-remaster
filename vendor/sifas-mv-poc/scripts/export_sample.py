"""Export a sample from decrypted MV bundles: textures (PNG), meshes (OBJ), clips (JSON typetree).
Usage: python -I export_sample.py <mv_dir> <out_dir> <member_prefix e.g. ch0001>"""
import json, os, sys
import UnityPy

root, out, member = sys.argv[1], sys.argv[2], sys.argv[3]
man = json.load(open(os.path.join(root, "manifest.json")))
os.makedirs(out, exist_ok=True)
for sub in ("textures", "meshes", "clips"):
    os.makedirs(os.path.join(out, sub), exist_ok=True)

def safe(n):
    return "".join(ch if ch.isalnum() or ch in "._-" else "_" for ch in n)

counts = {"textures": 0, "meshes": 0, "clips": 0}
for a in man["assets"]:
    env = UnityPy.load(os.path.join(root, a["file"]))
    names = {o.path_id: o for o in env.objects}
    member_bundle = any(o.type.name == "Texture2D" and o.read().m_Name.startswith(member) for o in env.objects)
    for obj in env.objects:
        tn = obj.type.name
        try:
            if tn == "Texture2D" and (a["table"] == "stage" or member_bundle):
                d = obj.read()
                d.image.save(os.path.join(out, "textures", safe(d.m_Name) + ".png"))
                counts["textures"] += 1
            elif tn == "Mesh" and (a["table"] == "stage" or member_bundle):
                d = obj.read()
                open(os.path.join(out, "meshes", f"{a['table']}_{safe(d.m_Name)}.obj"), "w").write(d.export())
                counts["meshes"] += 1
            elif tn == "AnimationClip" and a["table"] == "live_timeline":
                tt = obj.read_typetree()
                n = tt["m_Name"]
                if n.startswith(member) or n == "so0011_0000f_0355f_camera" or n.startswith("clip_ove"):
                    json.dump(tt, open(os.path.join(out, "clips", safe(n) + ".json"), "w"))
                    counts["clips"] += 1
        except Exception as e:
            print("skip", a["table"], tn, type(e).__name__, e)
print(counts)
