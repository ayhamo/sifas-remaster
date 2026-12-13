"""Census of the SIFAS stage tracks (read only, UnityPy over the converted library), for the SIFAS-song-on-arcade-stage show
(notes/arcade_coverage/sifshow/CENSUS.md, DESIGN.md).

Stage track rule (notes/arcade_coverage/custom_stage/DESIGN.md section 1): a track bound under /EntryPoint/Live/Stages/, or with no
binding entry under the root group StageEffect. Group tracks are never stage tracks. Post tracks (bound to Cameras) are not.

Usage:
  census.py scan <library win/mvs> <out raw.json>     one record per MV: every stage track with its clips and clip payloads
  census.py sum  <raw.json>                           the summary printed for CENSUS.md
"""
import json, os, sys, collections, statistics

STAGES = "/EntryPoint/Live/Stages/"


def scan(mvs, out):
    import UnityPy
    res = {}
    for d in sorted(os.listdir(mvs)):
        mp = os.path.join(mvs, d, "manifest.json")
        if not os.path.exists(mp):
            continue
        try:
            man = json.load(open(mp, encoding="utf8"))
            tl_hex = man.get("roots", {}).get("timeline")
            if not tl_hex:
                res[d] = {"skip": "no timeline (video / audio MV)"}
                continue
            ent = next(a for a in man["assets"] if a["asset_path_hex"] == tl_hex)
            env = UnityPy.load(os.path.normpath(os.path.join(mvs, d, ent["file"])))
        except Exception as e:
            res[d] = {"error": str(e)}
            continue
        objs = {o.path_id: o for o in env.objects}
        cls, tts = {}, {}
        for pid, o in objs.items():
            if o.type.name != "MonoBehaviour":
                continue
            try:
                cls[pid] = o.read().m_Script.read().m_ClassName
            except Exception:
                cls[pid] = "?"

        def tt(pid):
            if pid not in tts:
                try:
                    tts[pid] = objs[pid].read_typetree()
                except Exception:
                    tts[pid] = {}
            return tts[pid]

        def name_of(ref):
            if not isinstance(ref, dict) or ref.get("m_FileID", 0) != 0:
                return None
            o = objs.get(ref.get("m_PathID", 0))
            if o is None:
                return None
            try:
                return o.read().m_Name
            except Exception:
                return None

        tl = next((p for p, n in cls.items() if n == "TimelineAsset"), None)
        bi = next((p for p, n in cls.items() if n == "TimelineAssetBindingInfo"), None)
        if tl is None:
            res[d] = {"error": "no TimelineAsset"}
            continue
        binds = {}
        if bi is not None:
            for b in tt(bi).get("bindingInfos", []):
                binds[b.get("playableAssetPath")] = b.get("bindObjectPath")
        tracks, length = [], 0.0

        def payload(a):
            c = cls.get(a)
            t = tt(a) if a in cls else {}
            p = {"cls": c}
            for k, v in t.items():
                if k in ("m_GameObject", "m_Enabled", "m_Script", "m_Name", "m_EditorClassIdentifier"):
                    continue
                if k in ("m_Clip", "prefabGameObject"):
                    p[k] = name_of(v)
                    continue
                if isinstance(v, (int, float, str)) or (isinstance(v, dict) and set(v) <= {"r", "g", "b", "a", "x", "y", "z", "w"}):
                    p[k] = v
                elif k == "memberColors":
                    p[k] = v
            return p

        def walk(pid, path, names, muted):
            nonlocal length
            if pid not in cls:
                return
            t = tt(pid)
            name = t.get("m_Name", "")
            p = path + "/" + name
            n2 = names + [name]
            m2 = muted or bool(t.get("m_Muted"))
            clips = t.get("m_Clips", [])
            for c in clips:
                length = max(length, c.get("m_Start", 0.0) + c.get("m_Duration", 0.0))
            if cls[pid] != "GroupTrack":
                b = binds.get(p)
                stage = (b is not None and b.startswith(STAGES)) or (b is None and n2[0] == "StageEffect")
                if stage:
                    cl = []
                    for c in clips:
                        a = c.get("m_Asset", {}).get("m_PathID", 0)
                        cl.append({"s": round(c.get("m_Start", 0.0), 4), "d": round(c.get("m_Duration", 0.0), 4),
                                   "bi": round(c.get("m_BlendInDuration", 0.0), 3), "bo": round(c.get("m_BlendOutDuration", 0.0), 3),
                                   "ei": round(c.get("m_EaseInDuration", 0.0), 3), "eo": round(c.get("m_EaseOutDuration", 0.0), 3),
                                   "ci": round(c.get("m_ClipIn", 0.0), 4), "ts": round(c.get("m_TimeScale", 1.0), 4),
                                   "p": payload(a)})
                    cl.sort(key=lambda x: x["s"])
                    tracks.append({"path": p, "root": n2[0], "cat": n2[2] if len(n2) > 3 else (n2[1] if len(n2) > 2 else ""),
                                   "cls": cls[pid], "bind": b, "muted": m2, "clips": cl})
            for ch in t.get("m_Children", []):
                walk(ch.get("m_PathID", 0), p, n2, m2)

        for r in tt(tl).get("m_Tracks", []):
            walk(r.get("m_PathID", 0), "", [], False)
        res[d] = {"live": man.get("live_id"), "stage_id": man.get("live_stage_id"), "length": round(length, 3), "tracks": tracks}
        print(d, len(tracks), flush=True)
    json.dump(res, open(out, "w", encoding="utf8"))


def col(c):
    return (round(c["r"], 3), round(c["g"], 3), round(c["b"], 3), round(c.get("a", 1), 3)) if isinstance(c, dict) else None


def summary(raw):
    res = json.load(open(raw, encoding="utf8"))
    mvs = {k: v for k, v in res.items() if "tracks" in v}
    print("MVs:", len(res), "with a timeline:", len(mvs), "skipped:", sum(1 for v in res.values() if "skip" in v),
          "errors:", sum(1 for v in res.values() if "error" in v))
    lives = {v["live"] for v in mvs.values()}
    print("lives:", len(lives))
    # per category / class
    by = collections.defaultdict(lambda: {"mvs": set(), "tracks": 0, "clips": 0, "per_min": [], "dur": []})
    for k, v in mvs.items():
        L = max(v["length"], 1.0)
        for t in v["tracks"]:
            key = (t["cat"], t["cls"])
            e = by[key]
            e["mvs"].add(k); e["tracks"] += 1; e["clips"] += len(t["clips"])
            e["per_min"].append(len(t["clips"]) / L * 60)
            e["dur"] += [c["d"] for c in t["clips"]]
    print("\n| category | track class | MVs | tracks | clips | clips/min per track (median) | clip length s (median) |")
    print("|---|---|---|---|---|---|---|")
    for key, e in sorted(by.items(), key=lambda kv: -len(kv[1]["mvs"])):
        print(f"| {key[0]} | {key[1]} | {len(e['mvs'])} | {e['tracks']} | {e['clips']} | {statistics.median(e['per_min']):.1f} | "
              f"{statistics.median(e['dur']) if e['dur'] else 0:.2f} |")
    # clip payloads per clip class
    pay = collections.defaultdict(list)
    for k, v in mvs.items():
        for t in v["tracks"]:
            for c in t["clips"]:
                pay[c["p"]["cls"]].append((k, t, c))
    print()
    for cname, l in sorted(pay.items(), key=lambda kv: -len(kv[1])):
        ps = [c["p"] for _, _, c in l]
        print(f"## {cname}: {len(l)} clips in {len({k for k, _, _ in l})} MVs")
        keys = sorted({kk for p in ps for kk in p if kk != "cls"})
        for kk in keys:
            vals = [p.get(kk) for p in ps if kk in p]
            if not vals:
                continue
            if isinstance(vals[0], dict) and "r" in vals[0]:
                cc = collections.Counter(col(x) for x in vals)
                print(f"  {kk}: {len(cc)} distinct; top {cc.most_common(5)}")
            elif kk == "memberColors":
                n = collections.Counter(len(x) if isinstance(x, list) else -1 for x in vals)
                ty = collections.Counter(m.get("colorSpecifiedType") for x in vals if isinstance(x, list) for m in x)
                print(f"  memberColors: lengths {dict(n)}; entry colorSpecifiedType {dict(ty)}")
            elif isinstance(vals[0], dict):
                cc = collections.Counter(tuple(round(x.get(a, 0), 3) for a in ("x", "y", "z", "w") if a in x) for x in vals)
                print(f"  {kk}: {len(cc)} distinct; top {cc.most_common(4)}")
            else:
                cc = collections.Counter(vals)
                print(f"  {kk}: {len(cc)} distinct; top {cc.most_common(6)}")
    # names of the animated / spawned things
    anim = collections.Counter()
    ctl = collections.Counter()
    for k, v in mvs.items():
        for t in v["tracks"]:
            for c in t["clips"]:
                if c["p"]["cls"] == "CustomControlClip":
                    ctl[(t["cat"], (c["p"].get("prefabGameObject") or "?").split("_")[1] if "_" in (c["p"].get("prefabGameObject") or "") else c["p"].get("prefabGameObject"))] += 1
            if t["cls"] == "AnimationTrack":
                anim[t["path"].split("/")[-1]] += 1
    print("\nCustomControl prefab kinds (category, name part 2):", ctl.most_common(20))
    print("Stage AnimationTrack names:", anim.most_common(25))
    # changes per song: the union of clip starts over the light tracks (Ambient, Coloring, Flash Light, Emissive, Animation)
    nb, gaps = [], []
    for k, v in mvs.items():
        st = sorted({round(c["s"], 1) for t in v["tracks"] if t["cat"] in ("Ambient", "Coloring", "Flash Light", "Emissive") for c in t["clips"]})
        nb.append(len(st))
        gaps += [b - a for a, b in zip(st, st[1:])]
    if nb:
        print(f"\nlight change times per MV (union of Ambient / Coloring / Flash Light / Emissive clip starts, 0.1 s): median {statistics.median(nb)}, "
              f"max {max(nb)}, MVs with none {sum(1 for x in nb if x == 0)}; gap median {statistics.median(gaps):.2f} s")
    # per MV presence of each light source
    pres = collections.Counter()
    for k, v in mvs.items():
        cats = {t["cat"] for t in v["tracks"] if t["clips"]}
        pres[tuple(sorted(c for c in cats if c in ("Ambient", "Coloring", "Flash Light", "Emissive", "Display", "Audience", "Control")))] += 1
    print("\ncategory sets per MV (top):")
    for s, n in pres.most_common(12):
        print(f"  {n:4d} {s}")


if __name__ == "__main__":
    if sys.argv[1] == "scan":
        scan(sys.argv[2], sys.argv[3])
    else:
        summary(sys.argv[2])
