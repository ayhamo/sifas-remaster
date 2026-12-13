"""Arcade music id -> music.awb stream, by name: the stream cue names (/o/audio/music_streams.csv, music_streams.py) against
the music record's Japanese title and kana (s_music_datas strings) and the catalog's romaji title. A cue "audio_<music>_..."
names its music id directly. A cue whose music.acb CueId is the music id wins first (column by = "cue id", score 1.00).
Each stream goes to one song (best scores first). Checked against the audio-matched songs
(/o/audio/offsets.csv). Writes /o/audio/music_stream_map.csv (music,stream,title,cue,score,margin,by)."""
import sys, struct, csv, re, json, unicodedata, difflib
sys.path.insert(0, "/tools")
exec(open("/t/probe_music.py").read().split("for tag, name, p in walk")[0])
for tag, name, p in walk(open("/g/common/common.pac.arcade", "rb").read()):
    if name.startswith("live_datas"):
        doff, dsz = syms(p)["s_music_datas"]; d = p[doff:doff + dsz]; break
def cstr(o): return p[o:p.index(b"\0", o)].decode("utf-8", "replace")
PRE = re.compile(r"^(LL\d-mc\d+-|LS\d-mc\d+-|Aqours_BD\d+_|Track_|audio_\d+_\d+_)", re.I)
SUF = re.compile(r"(_?(gamever|game|ゲーム用|ゲームサイズ|ShortSize.*|short.*|ver|final ?mix.*|\d{6,}.*))+$", re.I)
def norm(s):
    s = unicodedata.normalize("NFKC", s); s = PRE.sub("", s); s = re.sub(r"_?\[[^\]]*\].*$", "", s); s = SUF.sub("", s)
    return re.sub(r"[\s\W_]+", "", s).lower()
def sim(a, b):
    if not a or not b: return 0.0
    if a == b: return 1.0
    if len(a) >= 4 and len(b) >= 4 and (a in b or b in a): return 0.95
    return difflib.SequenceMatcher(None, a, b).ratio()
cues = [(int(r["stream"]), r["name"]) for r in csv.DictReader(open("/o/audio/music_streams.csv", encoding="utf-8"))]
# The game's own link: music.acb's CueTable CueId is the music id (checked: 123 of the 126 name-matched songs agree; the 3
# that differ were name mistakes: 160/220 Mermaid festa vol.1/vol.2 swapped, 1050 matched to a menu bgm). A cue whose
# CueId equals the music id wins over any name score.
from acb_dump import read_utf
sp = open("/snd/sound.pac", "rb").read()
if sp[:4] == b"cmp\0": sp = unpack_cmp(sp)
acb = read_utf(next(sp[o:o + s] for t, n, o, s, h in parse_arc(sp) if n == "music.acb"))["rows"][0]
ctab = read_utf(acb["CueTable"])["rows"]
cue_id = {n["CueName"]: ctab[n["CueIndex"]]["CueId"] for n in read_utf(acb["CueNameTable"])["rows"]}
cat = {s["music"]: s["title"] for s in json.load(open("/cat/catalog.json", encoding="utf-8"))["songs"]}
songs = []
for k in range(0, len(d) - 0xC7, 0xC8):
    mid, mid2 = struct.unpack_from("<2i", d, k)
    if mid <= 0 or mid != mid2: continue
    t = cstr(struct.unpack_from("<Q", d, k + 0x40)[0]); kana = cstr(struct.unpack_from("<Q", d, k + 0x48)[0])
    songs.append((mid, t, [norm(t), norm(kana), norm(cat.get(mid, ""))]))
cand = []
for mid, t, keys in songs:
    for s, c in cues:
        m = re.match(r"audio_(\d{4})_", c)
        sc = 2.0 if cue_id.get(c) == mid else 1.0 if m and int(m.group(1)) == mid else max(sim(x, norm(c)) for x in keys)
        cand.append((sc, mid, s, c, t))
cand.sort(reverse=True)
best = {}
for mid, t, keys in songs:   # margin: own best vs second best stream, before the one-to-one assignment
    sc = sorted((c[0] for c in cand if c[1] == mid), reverse=True); best[mid] = sc[0] - sc[1]
taken_m, taken_s, rows = set(), set(), []
for sc, mid, s, c, t in cand:
    if mid in taken_m or s in taken_s: continue
    taken_m.add(mid); taken_s.add(s)
    rows.append(dict(music=mid, stream=s, title=t, cue=c, score="%.2f" % min(sc, 1.0), margin="%.2f" % min(best[mid], 1.0),
                     by="cue id" if sc == 2.0 else "name"))
rows.sort(key=lambda r: r["music"])
inv = {r["sifas_live"]: int(r["music"]) for r in csv.DictReader(open("/o/inventory.csv", encoding="utf-8")) if r["sifas_live"] and int(r["music"]) < 6000}
inv["90360"] = 360
known = {inv[r["sifas_live"]]: int(r["stream"]) for r in csv.DictReader(open("/o/audio/offsets.csv")) if r["sifas_live"] in inv}
ok = bad = 0
for r in rows:
    if r["music"] in known:
        if known[r["music"]] == r["stream"]: ok += 1
        else: bad += 1; print("MISMATCH", r, "audio says", known[r["music"]])
print("checked against audio:", ok, "ok,", bad, "wrong; songs", len(rows), "of", len(songs))
for r in sorted((r for r in rows if r["by"] == "name"), key=lambda r: float(r["score"]))[:15]: print("  low", r)
with open("/o/audio/music_stream_map.csv", "w", newline="", encoding="utf-8") as f:
    w = csv.DictWriter(f, fieldnames=list(rows[0])); w.writeheader(); w.writerows(rows)
