"""SIFAS lip-sync clips of every SIFAS MV the game plays -> notes/lyrics/sifas_lip.json {live_id: {"mv": folder, "clips": [[member, start, end], ...]}}.
Read from the MV's timeline bundle (unity/Build/library/win/lib/live_timeline/<timeline>.unity3d, manifest roots.timeline):
the MemberLipSyncTrack clips of all members, on the timeline clock, which is the song audio's clock (the SIFAS mouths
are authored to the game wav). This is the SIFAS game's own lip sync, independent of the arcade lip track
(face_*.txt) that fit.py / check.py use; notes/arcade_test/faces.md found the two agree syllable by syllable.
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/sifas_lip.py [live_id ...]"""
import os, sys, csv, json, glob
import UnityPy
sys.path.insert(0, os.path.dirname(__file__))
from lrc_common import ROOT

LIB = os.path.join(ROOT, "unity", "Build", "library", "win")
OUT = os.path.join(ROOT, "notes", "lyrics", "sifas_lip.json")


def clips_of(bundle):
    env = UnityPy.load(bundle)
    tt = {}
    for o in env.objects:
        if o.type.name != "MonoBehaviour": continue
        try: tt[o.path_id] = (o.read().m_Script.read().m_ClassName, o.read_typetree())
        except Exception: continue
    out = []
    for pid, (cn, t) in tt.items():
        if cn != "MemberLipSyncTrack": continue
        member = tt.get(t["m_Parent"]["m_PathID"], (None, {"m_Name": "?"}))[1]["m_Name"]
        for c in t["m_Clips"]:
            out.append([member, round(c["m_Start"], 4), round(c["m_Start"] + c["m_Duration"], 4)])
    return sorted(out, key=lambda r: (r[1], r[0]))


def main():
    songs = [r for r in csv.DictReader(open(os.path.join(ROOT, "notes", "lyrics", "songs.csv"), encoding="utf-8")) if r["kind"] == "sifas"]
    want = set(sys.argv[1:])
    res = json.load(open(OUT, encoding="utf-8")) if os.path.exists(OUT) else {}
    for r in songs:
        live = r["live_id"]
        if want and live not in want: continue
        # the folder the game plays (gate sweep_list uses _*03); any version of the live shares the song audio
        mv = sorted(glob.glob(os.path.join(LIB, "mvs", live + "_*")))
        if not mv: print(live, "no mv folder"); continue
        best = None
        for d in reversed(mv):
            man = json.load(open(os.path.join(d, "manifest.json"), encoding="utf-8"))
            tl = man.get("roots", {}).get("timeline")
            p = os.path.join(LIB, "lib", "live_timeline", "%s.unity3d" % tl) if tl else None
            if p and os.path.exists(p):
                best = (os.path.basename(d), clips_of(p)); break
        if not best: print(live, "no timeline"); continue
        res[live] = {"mv": best[0], "clips": best[1]}
        print(live, best[0], "lip clips", len(best[1]), flush=True)
    json.dump(res, open(OUT, "w", encoding="utf-8"), separators=(",", ":"))


if __name__ == "__main__":
    main()
