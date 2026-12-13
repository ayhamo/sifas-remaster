"""Per table: SerializedFile header fields and Texture2D stream usage in a sample of raw bundles (UnityPy, read-only)."""
import glob, sys, collections, random
import UnityPy
root = sys.argv[1]; per = int(sys.argv[2]) if len(sys.argv) > 2 else 15
random.seed(1)
for t in sorted(glob.glob(root + "/*")):
    fs = sorted(glob.glob(t + "/*.unity3d")); random.shuffle(fs)
    c = collections.Counter()
    for f in fs[:per]:
        env = UnityPy.load(f)
        for bf in env.files.values():
            for name, sf in getattr(bf, "files", {}).items():
                if not hasattr(sf, "objects"): continue
                h = sf.header
                c[("sf", h.version, sf._enable_type_tree, int(sf.target_platform), sf.big_endian if hasattr(sf,'big_endian') else h.endian)] += 1
                for o in sf.objects.values():
                    c[("type", o.type.name)] += 0
                    if o.type.name == "Texture2D":
                        tex = o.read()
                        c[("tex", int(tex.m_TextureFormat), bool(tex.m_StreamData and tex.m_StreamData.path), tex.m_MipCount > 1)] += 1
                    if o.type.name == "Shader":
                        st = o.read_typetree(); c[("shader_plats", tuple(st["platforms"]))] += 1
    print(t.split("/")[-1], dict(c))
