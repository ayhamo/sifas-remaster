"""Decode a SIFAS live timeline (Unity Playables) into scene.json, the input for the stage configs.

usage (Docker): python -I sifas_scene.py MV_DIR OUT.json [TRACK_PREFIX ...]
  MV_DIR = a decrypted MV from sifas-mv-poc (scripts/fetch_mv.py): the live_timeline/*.unity3d bundle holding the
           TimelineAsset is found automatically.
  TRACK_PREFIX defaults to /StageEffect and /MemberEffect.

scene.json = {"timeline": name, "duration": s, "tracks": {path: {"cls": track class, "fields": {...},
              "clips": [{"start", "duration", "ease_in", "ease_out", "blend_in", "blend_out", "cls": asset class,
                         "fields": {asset fields}}]}}}
Track paths are the group path, e.g. "/StageEffect/Expert/Ambient/MainStage". Clip fields keep Unity's names
(colors as {"r","g","b","a"}, references as "<Class name>"). Clips are sorted by start.
"""
import glob, json, os, sys
import UnityPy

SKIP = ("m_GameObject", "m_Enabled", "m_Script", "m_Name", "m_EditorHideFlags", "m_EditorClassIdentifier")


def load_timeline(mv):
    for f in sorted(glob.glob(os.path.join(mv, "live_timeline", "*.unity3d"))):
        env = UnityPy.load(f)
        objs = {o.path_id: o for o in env.objects}
        for o in env.objects:
            if o.type.name == "MonoBehaviour" and cls_of(o) == "TimelineAsset":
                return objs, o
    raise SystemExit("no TimelineAsset under %s/live_timeline" % mv)


def cls_of(o):
    try:
        return o.read().m_Script.read().m_ClassName
    except Exception:
        return o.type.name


def resolve(v, objs):
    if isinstance(v, dict):
        if set(v) == {"m_FileID", "m_PathID"}:
            if not v["m_PathID"]:
                return None
            o = objs.get(v["m_PathID"])
            if o is None or v["m_FileID"]:
                return "ext:%d:%d" % (v["m_FileID"], v["m_PathID"])
            try:
                return "<%s %s>" % (cls_of(o) if o.type.name == "MonoBehaviour" else o.type.name, o.read().m_Name)
            except Exception:
                return "<%s>" % o.type.name
        return {k: resolve(a, objs) for k, a in v.items()}
    if isinstance(v, list):
        return [resolve(a, objs) for a in v]
    return v


def main():
    mv, out = sys.argv[1:3]
    want = sys.argv[3:] or ["/StageEffect", "/MemberEffect"]
    objs, tl_obj = load_timeline(mv)
    tl = tl_obj.read_typetree()
    tracks = {}

    def walk(pid, path):
        o = objs.get(pid)
        if o is None:
            return
        tt = o.read_typetree()
        p = path + "/" + tt.get("m_Name", "")
        if any(p.startswith(w) for w in want) and tt.get("m_Clips"):
            clips = []
            for c in tt["m_Clips"]:
                a = objs.get(c["m_Asset"]["m_PathID"])
                at = a.read_typetree() if a is not None else {}
                clips.append(dict(start=c["m_Start"], duration=c["m_Duration"],
                                  ease_in=c.get("m_EaseInDuration", 0.0), ease_out=c.get("m_EaseOutDuration", 0.0),
                                  blend_in=c.get("m_BlendInDuration", -1.0), blend_out=c.get("m_BlendOutDuration", -1.0),
                                  cls=cls_of(a) if a is not None else None,
                                  fields=resolve({k: v for k, v in at.items() if k not in SKIP}, objs)))
            clips.sort(key=lambda c: c["start"])
            tracks[p] = dict(cls=cls_of(o), clips=clips,
                             fields=resolve({k: v for k, v in tt.items()
                                             if k not in SKIP + ("m_Clips", "m_Children", "m_Parent")}, objs))
        for ch in tt.get("m_Children", []):
            walk(ch["m_PathID"], p)

    for t in tl["m_Tracks"]:
        walk(t["m_PathID"], "")
    dur = max((c["start"] + c["duration"] for t in tracks.values() for c in t["clips"]), default=0.0)
    json.dump(dict(timeline=tl["m_Name"], duration=dur, tracks=tracks), open(out, "w"), indent=1)
    print("%s: %d tracks, %.3f s -> %s" % (tl["m_Name"], len(tracks), dur, out))
    for p, t in sorted(tracks.items()):
        print("  %-55s %-28s %3d clips" % (p, t["cls"], len(t["clips"])))


if __name__ == "__main__":
    main()
