"""Report Unity version, build target and shader platforms of decrypted bundles. Usage: python -I unity_info.py <mv_dir>"""
import collections, json, os, sys
import UnityPy

root = sys.argv[1]
man = json.load(open(os.path.join(root, "manifest.json")))
versions, targets, platforms, scripts = collections.Counter(), collections.Counter(), collections.Counter(), collections.Counter()
for a in man["assets"]:
    path = os.path.join(root, a["file"])
    hdr = open(path, "rb").read(64).split(b"\0")
    versions[(hdr[2].decode(), hdr[3].decode())] += 1
    env = UnityPy.load(path)
    for f in env.files.values():
        for sf in getattr(f, "files", {}).values():
            tp = getattr(sf, "target_platform", None)
            if tp is not None:
                targets[str(tp)] += 1
    for obj in env.objects:
        if obj.type.name == "Shader":
            tt = obj.read_typetree()
            for p in tt.get("platforms", []):
                platforms[p] += 1
        elif obj.type.name == "MonoScript":
            tt = obj.read_typetree()
            scripts[(tt.get("m_AssemblyName"), tt.get("m_Namespace"))] += 1
print("bundle engine versions:", dict(versions))
print("target platforms:", dict(targets))
print("shader GPU program platforms (enum ids):", dict(platforms))
print("script assemblies:", dict(scripts.most_common(20)))
