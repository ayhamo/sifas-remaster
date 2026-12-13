"""Map timeline bundles: TimelineAssets, their tracks, clip counts, and director/prefab objects.
Usage: python -I timeline_map.py <mv_dir>"""
import collections, json, os, sys
import UnityPy

root = sys.argv[1]
man = json.load(open(os.path.join(root, "manifest.json")))
for a in man["assets"]:
    if a["table"] != "live_timeline":
        continue
    env = UnityPy.load(os.path.join(root, a["file"]))
    objs = {o.path_id: o for o in env.objects}
    print(f"\n#### bundle {a['asset_path']!r} size={a['size']:,}")
    ab = [o for o in env.objects if o.type.name == "AssetBundle"]
    if ab:
        tt = ab[0].read_typetree()
        print("  container:", [k for k, _ in tt.get("m_Container", [])][:10])
    cls_count = collections.Counter()
    for o in env.objects:
        if o.type.name != "MonoBehaviour":
            continue
        tt = o.read_typetree()
        sc = o.read().m_Script.read()
        cls = f"{sc.m_Namespace}.{sc.m_ClassName}"
        cls_count[cls] += 1
        if sc.m_ClassName == "TimelineAsset":
            print(f"  TimelineAsset {tt['m_Name']!r} duration fields:", {k: tt[k] for k in tt if 'Duration' in k or 'FrameRate' in k})
            for ref in tt.get("m_Tracks", []):
                t = objs.get(ref["m_PathID"])
                if t is None:
                    print("    track (external)", ref); continue
                ttt = t.read_typetree(); tsc = t.read().m_Script.read()
                children = len(ttt.get("m_Children", []))
                print(f"    track {tsc.m_ClassName:28s} {ttt['m_Name']!r:40s} clips={len(ttt.get('m_Clips', []))} children={children}")
                for cref in ttt.get("m_Children", [])[:40]:
                    c = objs.get(cref["m_PathID"])
                    if c:
                        ct = c.read_typetree(); csc = c.read().m_Script.read()
                        print(f"       - {csc.m_ClassName:26s} {ct['m_Name']!r:38s} clips={len(ct.get('m_Clips', []))}")
    print("  MonoBehaviour classes:", dict(cls_count.most_common(12)))
    for o in env.objects:
        if o.type.name == "GameObject":
            g = o.read()
            comps = [c.read().type.name if hasattr(c, 'read') else '?' for c in []]
    roots = []
    for o in env.objects:
        if o.type.name == "Transform":
            t = o.read_typetree()
            if t["m_Father"]["m_PathID"] == 0:
                go = objs[t["m_GameObject"]["m_PathID"]].read_typetree()
                roots.append((go["m_Name"], len(t["m_Children"])))
    print("  root GameObjects:", roots[:15])
