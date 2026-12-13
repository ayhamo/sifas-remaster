"""Every live id the installed game can play -> notes/lyrics/songs.csv.
SIFAS songs: the live ids of unity/Build/library/win/mvs/<live_id>_<asset>/ (one row per live id; dance, movie and audio-only
MVs alike). Arcade-only songs: unity/Build/ArcadeMV/<live_id>/. Audio = the manifest's bgm_file (relative to its folder), the
file the player plays; length read from the wav.
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/song_list.py"""
import os, sys, csv, json, glob
import soundfile as sf

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
BUILD = os.path.join(ROOT, "unity", "Build")
OUT = os.path.join(ROOT, "notes", "lyrics", "songs.csv")


def rel(p):
    return os.path.relpath(p, ROOT).replace("\\", "/")


def audio(man_path):
    j = json.load(open(man_path, encoding="utf8"))
    p = os.path.normpath(os.path.join(os.path.dirname(man_path), j["bgm_file"].replace("\\", "/")))
    return j, p


def main():
    songs = {s["live_id"]: s for s in json.load(open(os.path.join(BUILD, "library", "ui", "data", "songs.json"), encoding="utf8"))["songs"]}
    rows, problems = [], []
    by_live = {}
    for m in sorted(glob.glob(os.path.join(BUILD, "library", "win", "mvs", "*", "manifest.json"))):
        live = int(os.path.basename(os.path.dirname(m)).split("_")[0])
        by_live.setdefault(live, []).append(m)
    for live, mans in sorted(by_live.items()):
        s = songs.get(live)
        j, wav = audio(mans[0])
        others = {audio(x)[1] for x in mans[1:]}
        if others - {wav}: problems.append("%d: MV folders play different audio %s" % (live, sorted(others | {wav})))
        kind = ("movie" if j.get("movie_file") else "audio-only") if j.get("is_movie") else "sifas"
        rows.append(dict(live_id=live, kind=kind, name=s["name"] if s else "", pronunciation=s["pronunciation"] if s else "",
                         group=(s.get("member_group") or {}).get("name", "") if s else "", unit=(s.get("unit") or {}).get("name", "") if s and s.get("unit") else "",
                         mv_dirs=len(mans), audio=rel(wav)))
        if not s: problems.append("%d: not in songs.json" % live)
    for m in sorted(glob.glob(os.path.join(BUILD, "ArcadeMV", "*", "manifest.json"))):
        j, wav = audio(m)
        live = int(j["live_id"])
        donor = int(j["donor_mv"].split("_")[0])
        d = songs.get(donor, {})
        rows.append(dict(live_id=live, kind="arcade", name=j.get("title", ""), pronunciation=j.get("pronunciation", ""),
                         group=(d.get("member_group") or {}).get("name", ""), unit="", mv_dirs=1, audio=rel(wav)))
    for r in rows:
        p = os.path.join(ROOT, r["audio"])
        if not os.path.isfile(p):
            problems.append("%d: audio missing %s" % (r["live_id"], r["audio"])); r["wav_len"] = ""; continue
        i = sf.info(p)
        r["wav_len"] = "%.4f" % (i.frames / i.samplerate)
    os.makedirs(os.path.dirname(OUT), exist_ok=True)
    with open(OUT, "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["live_id", "kind", "name", "pronunciation", "group", "unit", "mv_dirs", "audio", "wav_len"])
        w.writeheader(); w.writerows(rows)
    from collections import Counter
    print("rows", len(rows), dict(Counter(r["kind"] for r in rows)), "unique live ids", len({r["live_id"] for r in rows}))
    print("audio present", sum(1 for r in rows if r["wav_len"]), "of", len(rows))
    for p in problems: print("PROBLEM", p)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
