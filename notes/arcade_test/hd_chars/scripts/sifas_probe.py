"""List SIFAS member_model bundles: meshes (vtx, blendshapes, bones), textures, materials. Read-only."""
import UnityPy, glob, os
for f in sorted(glob.glob("/s/member_model/*.unity3d")):
    env = UnityPy.load(f)
    items = []
    for o in env.objects:
        tn = o.type.name
        if tn in ("Mesh", "Texture2D", "Material", "SkinnedMeshRenderer", "Avatar", "GameObject"):
            try:
                d = o.read()
                n = getattr(d, "m_Name", "")
                if tn == "Mesh":
                    bs = d.m_Shapes.shapes if d.m_Shapes else []
                    items.append(f"Mesh {n} v={d.m_VertexCount} sub={len(d.m_SubMeshes)} shapes={len(bs)} bones={len(d.m_BoneNameHashes)}")
                elif tn == "Texture2D":
                    items.append(f"Tex {n} {d.m_Width}x{d.m_Height} {d.m_TextureFormat}")
                elif tn == "Material":
                    items.append(f"Mat {n} shader={d.m_Shader.read().m_ParsedForm.m_Name if d.m_Shader else None}")
                elif tn == "Avatar":
                    items.append(f"Avatar {n}")
            except Exception as e:
                items.append(f"{tn} ?{type(e).__name__}")
    if any("ch0001" in i for i in items) or any(i.startswith("Mesh") for i in items):
        print("==", os.path.basename(f))
        for i in items:
            if not i.startswith("GameObject"): print("  ", i)
