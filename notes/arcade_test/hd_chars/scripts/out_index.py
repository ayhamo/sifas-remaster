"""Outfit list and names from the arcade catalogue (OUTFITS.md).

  out_index.py list  <catalog.json> <game dir>               -> one line per catalogue outfit of μ's / Aqours:
                                                                "<SIFAS member id> <arcade id> d<series> <ok|nopac>"
  out_index.py index <catalog.json> <ArcadeOutfits dir> [out] -> rewrites <dir>/index.json (or writes <out>): every series a
                                                                song names (songs[].costumeSeries, first song in catalogue
                                                                order: its costumeName, else its title; the 25 + Saint Snow
                                                                d200 / d217 as before), then every other series folder
                                                                there: the catalogue costume name (characters[].costumes),
                                                                then the Saint Snow series (c21 / c22: their outfits are
                                                                song hd files, no folder here; d260 "Snow Paint Memories";
                                                                not d999, the card table's dummy).
Member ids: arcade c01-c09 = SIFAS 1-9, c11-c19 = SIFAS 101-109. Saint Snow (21, 22) is left out (no SIFAS members).
The 2 card variants per series (costumes[].variant 0 / 1) share one model and one texture set (one .pac per series), so
one outfit per series."""
import json
import os
import sys

mode, cat = sys.argv[1], json.load(open(sys.argv[2], encoding="utf-8"))
chars = [c for c in cat["characters"] if c["id"] <= 19]
if mode == "list":
    g = sys.argv[3]
    for c in chars:
        sid = c["id"] if c["id"] < 10 else c["id"] + 90
        for s in sorted({x["series"] for x in c["costumes"]}):
            p = "%s/chr/c%02d/d%03d/d%03d.pac" % (g, c["id"], s, s)
            print(sid, c["id"], "d%03d" % s, "ok" if os.path.exists(p) else "nopac")
elif mode == "index":
    d = sys.argv[3]
    song = {}
    for s in cat["songs"]:
        if s.get("costumeSeries") is not None: song.setdefault("d%03d" % int(s["costumeSeries"]), s.get("costumeName") or s["title"])
    costume = {}
    for c in chars:
        for x in c["costumes"]: costume.setdefault("d%03d" % x["series"], x["name"])
    ser = sorted({n.split("_", 1)[1] for n in os.listdir(d) if n.startswith("c") and "_" in n and os.path.isdir(os.path.join(d, n))})
    idx = dict(song)   # every series a song names (also Saint Snow d200 / d217, as before), then the installed rest
    idx.update({s: costume.get(s) or s for s in ser if s not in song})
    for c in cat["characters"]:   # Saint Snow (MvDeckUi.ArcOwnOf matches a song title to these names)
        if c["id"] in (21, 22):
            for x in c["costumes"]:
                if x["series"] != 999: idx.setdefault("d%03d" % x["series"], x["name"])
    idx = dict(sorted(idx.items()))
    out = sys.argv[4] if len(sys.argv) > 4 else os.path.join(d, "index.json")
    with open(out, "w", encoding="utf-8") as f: json.dump(idx, f, ensure_ascii=False, indent=1)
    print("index.json", len(idx), "series,", sum(1 for s in ser if s in song), "song titles,",
          sum(1 for s in ser if s not in song and s in costume), "costume names,", sum(1 for s in ser if s not in song and s not in costume), "unnamed")
