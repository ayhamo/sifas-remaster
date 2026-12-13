"""Check every lyrics file in unity/Build/library/lyrics against the player's rules (no audio analysis).
Per file: UTF-8, parses as Lyrics.cs parses it (no ignored lines), not empty, stamps in file order, first stamp >= 0,
no stamp after the wav length (after [offset]); the live id is a playable song (notes/lyrics/songs.csv).
Sync, where an arcade lip track exists (unity/Build/Arcade/<live>/face_*.txt, on the SIFAS MV clock; 123 songs): the
share of line starts within 0.5 s of a lip phrase start (a mouth clip after >= 0.12 s of closed mouths), next to the
same share with the lines moved by +-1.5 s (what an unsynced file scores). The arcade cut may differ from the game's
in places, so a low share is a pointer to look, not proof.
Second reference, for SIFAS songs (notes/lyrics/sifas_lip.json from sifas_lip.py, 110 songs): the SIFAS MV's own lip
sync on the same wav, phrase starts per member (lrc_common.sifas_onsets). It is sparser: a synced file scores about
0.42 there, the same lines +-1.5 s about 0.10, so SIFAS_POOR is 0.25. A song is poor sync when its arcade share is below
POOR, or, without an arcade lip track, its SIFAS share is below SIFAS_POOR.
Writes notes/lyrics/check.csv; prints failures and totals. Exit 1 when a file fails a hard rule.
Run: .venv/Scripts/python.exe -I -X utf8 tools/lyrics/check.py [live_id ...]"""
import os, sys, csv, glob
import numpy as np
sys.path.insert(0, os.path.dirname(__file__))
from lrc_common import ROOT, LYRICS_DIR, parse_name, parse_player, lip_track, lip_onsets, sifas_onsets, near

NOTES = os.path.join(ROOT, "notes", "lyrics")
POOR = 0.4    # lip share below this = poor sync (an unsynced file scores about 0.2)
SIFAS_POOR = 0.25


def main():
    songs = {r["live_id"]: r for r in csv.DictReader(open(os.path.join(NOTES, "songs.csv"), encoding="utf-8"))}
    want = set(sys.argv[1:])
    files = sorted(f for f in glob.glob(os.path.join(LYRICS_DIR, "*.lrc")))
    per_song, fails, rows = {}, [], []
    for f in files:
        name = os.path.basename(f)
        pn = parse_name(name)
        if pn is None: fails.append((name, ["name not read by the player"])); continue
        live, lang = pn
        if lang.startswith("test"): continue
        if want and live not in want: continue
        errs = []
        if live not in songs: errs.append("live id not playable")
        try:
            lines, raw_stamps, off, skipped = parse_player(f)
        except UnicodeDecodeError as e:
            fails.append((name, ["not UTF-8: %s" % e])); continue
        wav = float(songs[live]["wav_len"]) if live in songs else 1e9
        if skipped: errs.append("%d line(s) ignored by the player" % skipped)
        if not any(x for _, x in lines): errs.append("no text lines")
        if any(b < a for a, b in zip(raw_stamps, raw_stamps[1:])): errs.append("stamps out of order")
        if lines and lines[0][0] < 0: errs.append("first stamp < 0 (%.2f)" % lines[0][0])
        late = [t for t, _ in lines if t > wav]
        if late: errs.append("%d stamp(s) after the wav end %.2f (last %.2f)" % (len(late), wav, max(late)))
        if errs: fails.append((name, errs))
        text = [(t, x) for t, x in lines if x]
        rows.append(dict(file=name, live_id=live, lang=lang, lines=len(text), first=round(lines[0][0], 2) if lines else "",
                         last=round(lines[-1][0], 2) if lines else "", offset_ms=int(off), errors="; ".join(errs)))
        per_song.setdefault(live, {})[lang] = text
    sync = []
    for live, langs in sorted(per_song.items(), key=lambda kv: int(kv[0])):
        lang = "ja" if "ja" in langs else "romaji" if "romaji" in langs else sorted(langs)[0]
        starts = np.array([t for t, _ in langs[lang]])
        rec = dict(live_id=live, name=songs.get(live, {}).get("name", ""), langs=",".join(sorted(langs)), lang_checked=lang,
                   lines=len(starts), lip_onset=None, lip_shifted=None, sifas_onset=None, sifas_shifted=None, poor_sync=False)
        clips = lip_track(live)
        if clips:
            on = lip_onsets(clips)
            rec["lip_onset"] = near(starts, on)
            # the same lines moved by +-1.5 s: what an unsynced file would score
            rec["lip_shifted"] = (near(starts - 1.5, on) + near(starts + 1.5, on)) / 2
            rec["poor_sync"] = rec["lip_onset"] < POOR
        so = sifas_onsets(live)
        if so is not None and len(starts):
            rec["sifas_onset"] = near(starts, so)
            rec["sifas_shifted"] = (near(starts - 1.5, so) + near(starts + 1.5, so)) / 2
            if not clips: rec["poor_sync"] = rec["sifas_onset"] < SIFAS_POOR
        sync.append(rec)
    with open(os.path.join(NOTES, "check.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(sync[0].keys()) if sync else ["live_id"])
        w.writeheader()
        for s in sync: w.writerow({k: (round(v, 3) if isinstance(v, float) else v) for k, v in s.items()})
    for name, errs in fails: print("FAIL", name, "|", "; ".join(errs))
    for s in sync:
        if s["poor_sync"]:
            print("POOR SYNC", s["live_id"], s["name"], "lip %.2f (shifted %.2f)" % (s["lip_onset"], s["lip_shifted"]) if s["lip_onset"] is not None
                  else "sifas %.2f (shifted %.2f)" % (s["sifas_onset"], s["sifas_shifted"]))
    lo = [s["lip_onset"] for s in sync if s["lip_onset"] is not None]
    ls = [s["lip_shifted"] for s in sync if s["lip_shifted"] is not None]
    print("files %d (%s), songs %d, hard failures %d, poor sync %d" % (
        len(rows), ", ".join("%s %d" % (l, sum(1 for r in rows if r["lang"] == l)) for l in sorted({r["lang"] for r in rows})),
        len(sync), len(fails), sum(1 for s in sync if s["poor_sync"])))
    if lo: print("line starts within 0.5 s of a lip phrase start: median %.3f (shifted +-1.5 s: %.3f) over %d songs with a lip track" % (
        np.median(lo), np.median(ls), len(lo)))
    so = [s["sifas_onset"] for s in sync if s["sifas_onset"] is not None]; ss = [s["sifas_shifted"] for s in sync if s["sifas_shifted"] is not None]
    if so: print("line starts within 0.5 s of a SIFAS lip phrase start: median %.3f (shifted +-1.5 s: %.3f) over %d songs; without an arcade track %d, poor %d" % (
        np.median(so), np.median(ss), len(so), sum(1 for s in sync if s["sifas_onset"] is not None and s["lip_onset"] is None),
        sum(1 for s in sync if s["sifas_onset"] is not None and s["lip_onset"] is None and s["poor_sync"])))
    nolip = [s for s in sync if s["lip_onset"] is None and s["sifas_onset"] is None]
    print("no lip reference at all: %d songs" % len(nolip))
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
