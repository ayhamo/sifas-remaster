"""Inventory decrypted MV bundles with UnityPy. Usage: python -I inspect_mv.py <mv_dir>"""
import collections, json, os, sys
import UnityPy

root = sys.argv[1]
man = json.load(open(os.path.join(root, "manifest.json")))
by_table = collections.defaultdict(collections.Counter)
clips, meshes, textures, monos = [], [], [], collections.Counter()
for a in man["assets"]:
    env = UnityPy.load(os.path.join(root, a["file"]))
    for obj in env.objects:
        tn = obj.type.name
        by_table[a["table"]][tn] += 1
        try:
            if tn == "AnimationClip":
                d = obj.read()
                clips.append((a["table"], d.m_Name, round(getattr(d.m_MuscleClipInfo if hasattr(d, "m_MuscleClipInfo") else d, "m_StopTime", 0) or 0, 2) if False else None))
            elif tn == "Mesh":
                d = obj.read()
                meshes.append((a["table"], d.m_Name, getattr(d, "m_VertexCount", None) or len(getattr(d, "m_Vertices", []) or [])))
            elif tn == "Texture2D":
                d = obj.read()
                textures.append((a["table"], d.m_Name, d.m_Width, d.m_Height))
            elif tn == "MonoBehaviour":
                d = obj.read()
                script = d.m_Script.read() if d.m_Script else None
                monos[script.m_ClassName if script else "?"] += 1
        except Exception as e:
            print("  read error", a["table"], tn, e)

print("== object types per asset table")
for t, c in by_table.items():
    print(t, dict(c.most_common()))
print("\n== MonoBehaviour script classes")
print(dict(monos.most_common(40)))
print(f"\n== {len(clips)} AnimationClips")
for c in clips[:80]:
    print("  ", c[0], c[1])
print(f"\n== {len(meshes)} Meshes (first 40)")
for x in meshes[:40]:
    print("  ", x)
print(f"\n== {len(textures)} Texture2D (first 30)")
for x in textures[:30]:
    print("  ", x)
