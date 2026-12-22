"""The arcade's own stage and outfit series of each arcade song the player has data for -> song_table.json, installed as
<exe>/Arcade/song_table.json and read by the deck screen (MvDeckUi: the "Original Arcade" tab and the default stage).

Sources (read, nothing typed by hand):
 - the player's lives: every <exe>/Arcade/<live> folder; its arcade music id and kind (group: 0 mu's, 1 Aqours, 2 Saint Snow)
   from <exe>/ArcadeStages/songs/cues_<live>.json ("music", "group", arc_stage_show.py song form)
 - the arcade's demo table (ll3.exe rva b4fa08, 30 rows of 0x24 bytes, filled at start-up; dumped from the running engine by
   the viewer: SIFAC-MVViewer/run/engine_tables.txt "## demo"): +4 music, +8 costume series, +0xc stage id (s_stage_datas),
   +0x14.. the lineup bytes (= s_music_datas +0x1c), +0x1c count. The only per-song stage / outfit pairing in the arcade data
   (notes/arcade_stage/README.md "What the arcade does": read by the demo / attract path; in play the stage select offers the
   group's rows and the player's cards pick the outfits). 18 musics; a music with several rows takes its first (1020: rows
   5 / 13 give stage 101 / 102, outfit 90 both).
 - else the outfit series named after the song: the card table (engine_tables.txt "## card", rva b4dad8, 0x40-byte rows:
   +0 card id, +0x10 chara, +0x14 series, +0x18 dress name) series whose dress name is the song's s_music_datas title
   ("## demo2", +0x40) or that title + "(AC)", worn by a girl of the song's group (1380 Awaken the power: d117 Aqours, d217
   Saint Snow); e.g. 180 "タカラモノズ" -> d007 (night_c/tools/song_series.py: the viewer catalogue's costumeSeries missed it)
 - else no outfit: in play the player's cards dress the girls (outfit_picker/README.md)
 - stage of a song with no demo row: the stage select's default (traced night_c/NOTES.md "Stage select default"): the select
   (SetupProcessLiveSelect, ctor 1df5b0 zeroes the cursor +0xb8) lists the s_stage_datas rows (b5c208 = the s_stage_datas
   symbol itself, 261e30, so file order) whose kind (+0x18) is the group mode (1e0d10; the song list keeps the songs of that
   mode, 10d8f2), locked rows included but flagged (10d760); the cursor moves only to the session's last stage
   ([b4cd88]+0xeedf0c, zeroed with the live struct by 1136b0 / 176ec0, written by 1ed8e0 after a pick; 1e0d62 / 1e0d8f), else it
   stays on the first listed row: the first s_stage_datas row of the song's kind (0 mu's -> 1 st001, 1 Aqours -> 102 st102,
   2 Saint Snow -> 311 st111). stageSource "demo" or "select".
 - the arcade stage table (common.pac.arcade stage_datas.bin, stage_table.py table()): stage id -> stNNN file (311 -> st111)

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/gen/song_defaults.py <exe dir> <out json> [engine_tables.txt] [catalog.json]
(write it to a staging path, then install it as <exe>/Arcade/song_table.json; catalog.json gives only the English title)
"""
import json, os, re, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import stage_table

V = (__import__("os").environ["ARCADE_ROOT"] + r"/viewer/SIFAC-MVViewer")
TABLES = V + "/run/engine_tables.txt"
CAT = V + "/data/catalog.json"


def demo_rows(path):
    """engine_tables.txt "## demo" rows as dicts {field index: int} (fields absent in the dump are 0)"""
    rows, on = [], False
    for line in open(path, encoding="utf-8"):
        if line.startswith("## "):
            on = line.startswith("## demo ")
            continue
        if on and re.match(r"\d+:", line):
            rows.append({int(k, 16): int(v) for k, v in re.findall(r"\b([0-9a-f]+):(-?\d+)\b", line.split(":", 1)[1])})
    return rows


def section(path, name):
    """engine_tables.txt rows of a section as dicts {field index: int or str}"""
    rows, on = [], False
    for line in open(path, encoding="utf-8"):
        if line.startswith("## "):
            on = line.startswith("## %s " % name)
            continue
        if on and re.match(r"\d+:", line):
            r = {}
            for k, t, n in re.findall(r'\b([0-9a-f]+):(?:"([^"]*)"|(-?\d+))', line.split(":", 1)[1]):
                r[int(k, 16)] = t if t or not n else int(n)
            rows.append(r)
    return rows


GROUP_CHARAS = {0: range(1, 10), 1: range(11, 20), 2: (21, 22)}


def song_series(tables):
    """music id -> the card series named after the song, worn by a girl of the song's group (sorted list)"""
    by_name = {}
    for c in section(tables, "card"):
        if isinstance(c.get(6), str) and c.get(5):
            by_name.setdefault(c[6], {}).setdefault(c[5], set()).add(c.get(4, 0))
    out = {}
    for m in section(tables, "demo2"):
        t, kind = m.get(0x10), m.get(4, 0)
        if not isinstance(t, str):
            continue
        sers = dict(by_name.get(t, {})); sers.update(by_name.get(t + "(AC)", {}))
        own = sorted(ser for ser, ch in sers.items() if ch & set(GROUP_CHARAS.get(kind, ())))
        if own:
            out[m[0]] = own
    return out


def select_default(rows):
    """group kind -> the stage select's first row (file order) and its lock flag (+0x1e)"""
    first = {}
    for r in rows:
        first.setdefault(r["kind"], r)
    return first


def main(exe, dst, tables=TABLES, cat_path=CAT):
    arcade = os.path.join(exe, "Arcade"); songs = os.path.join(exe, "ArcadeStages", "songs")
    demo = {}
    for r in demo_rows(tables):
        demo.setdefault(r.get(1, 0), r)   # first row of a music
    cat = {}
    for s in json.load(open(cat_path, encoding="utf-8"))["songs"]:
        cat.setdefault(s["music"], s)
    rows = stage_table.table()
    files = {r["id"]: "st%03d" % r["file"] for r in rows}
    first = select_default(rows)
    named = song_series(tables)
    out, missing = [], []
    for d in sorted(os.listdir(arcade)):
        if not d.isdigit() or not os.path.isdir(os.path.join(arcade, d)):
            continue
        live = int(d); f = os.path.join(songs, "cues_%d.json" % live)
        if not os.path.exists(f):
            missing.append(live); continue
        c = json.load(open(f, encoding="utf-8")); m = c["music"]
        dm, ct = demo.get(m), cat.get(m)
        sid, ssrc = (dm.get(3, 0), "demo") if dm and dm.get(3) else (first[c["group"]]["id"], "select") if c["group"] in first else (0, "")
        if sid and sid not in files:
            raise SystemExit("live %d: stage id %d not in s_stage_datas" % (live, sid))
        ser, src = (dm.get(2, 0), "demo") if dm and dm.get(2) else ((named.get(m) or [0])[0], "title")
        if len(named.get(m, ())) > 1 and not (dm and dm.get(2)):
            raise SystemExit("music %d: several song-named series of its group %s" % (m, named[m]))
        out.append({"live": live, "music": m, "kind": c["group"], "title": (ct or {}).get("title", ""),
                    "stage": sid, "stageFile": files.get(sid, ""), "stageSource": ssrc,
                    "costume": "d%03d" % ser if ser else "", "costumeSource": src if ser else ""})
    res = {"v": 3, "source": "ll3.exe demo table (engine_tables.txt b4fa08) stage / costume series; else stage = the stage "
           "select's first row of the song's kind (s_stage_datas file order), outfit = the card series named after the song "
           "(engine_tables.txt card / demo2 titles); s_stage_datas id -> file; cues_<live>.json music", "lives": out}
    json.dump(res, open(dst, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    for k, r in sorted(first.items()):
        print("select default kind %d: id %d %s lock flag %d" % (k, r["id"], files[r["id"]], (r["light"] >> 16) & 0xff))
    print("%s: %d lives, %d with a stage (%d demo, %d select), %d with an outfit series (%d demo, %d song-named); no cues: %s" % (dst, len(out),
          sum(1 for x in out if x["stage"]), sum(1 for x in out if x["stageSource"] == "demo"), sum(1 for x in out if x["stageSource"] == "select"),
          sum(1 for x in out if x["costume"]),
          sum(1 for x in out if x["costumeSource"] == "demo"), sum(1 for x in out if x["costumeSource"] == "title"), missing or "none"))
    for x in out:
        print(x["live"], x["music"], x["kind"], (x["stageFile"] + " " + x["stageSource"]).strip() or "-", (x["costume"] + " " + x["costumeSource"]).strip() or "-", x["title"])


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2], *(sys.argv[3:5]))
