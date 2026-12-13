"""Which music.awb stream a song's note charts were written on, measured from the audio: a cross-check of the stream map.
The map itself takes the game's own link (music.acb CueId = music id, music_streams_match.py); this tool only confirms it
from the audio, and it is NOT reliable enough to pick a stream on its own (self_check 2026-11-19 against the cue ids:
64 decided right, 7 decided wrong, 51 undecided of 122 songs).
Args: <music 4-digit>...  (drun.sh; needs /o/audio/arcade_env.npz from audio_offset.py index). Every run scores all
arcade songs, because the decision needs them (step 2), and checks itself on the songs with a cue id stream (step 4).
1 The note times of all difficulties (scd ticks at the chart tempo) are laid on each stream's onset envelope (100/s,
  z-scored) with tick 0 at the chart header's music time (+0x14, ms, median over the difficulties; arc_face.py).
  anchored(song, stream) = best mean envelope at the notes within +-0.05 s of the header.
2 Per-stream null: the raw anchored score alone does not pick the song. Loop bgms, medleys and other songs of the same
  tempo score high at an arbitrary phase (measured: 0020 -> 87 SUNNY DAY SONG 1.96 vs its own 74 Snow halation 1.62; 0010
  -> 36 menu bgm; raw pick right for 66 of 114 songs). So each stream is compared with itself under every
  other song's chart: score = (anchored - median over songs) / (1.4826 * MAD over songs). Still only 70 of 114 right.
3 Header test: slide the notes over the whole stream (-5..+30 s, 10 ms). For the stream the chart was written on, the
  best alignment anywhere is at the header; a same-tempo stream that only happens to be in phase there peaks elsewhere
  (0020: 74 peaks at 5.55 = header, decoy 87 at 12.14). A candidate = score >= CAND and slide peak within 0.05 s of
  the header. The song is decided only when exactly one stream is a candidate; else "undecided" (the right stream can
  also fail the test: 0200's own stream peaks 2.9 s after the header, a repeated chorus).
4 self_check: rule 3 on every song whose map row is by "cue id" (music_stream_map.csv): decided right,
  decided wrong (with the cases), undecided.
Prints one JSON line per asked music, then the self_check line."""
import sys, os, struct, json, csv
sys.path[:0] = ["/tools", "/deps", "/t"]
import numpy as np
from pac_list import parse_arc, unpack_cmp
import scd

R = 100
CAND = 5.0
E = {}
for k, v in np.load("/o/audio/arcade_env.npz").items():
    v = v.astype(np.float64); E[int(k[1:])] = (v - v.mean()) / (v.std() + 1e-9)
S = sorted(E)


def walk(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try: L = parse_arc(b)
    except AssertionError: return
    for t, n, o, s, h in L:
        p = b[o:o + s]
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        yield n, p
        yield from walk(p)


def chart(M):
    pac = f"/g/live/{M}/{M}.pac.arcade"
    if not os.path.exists(pac): pac = f"/g/live/{M}/{M}.pac"
    if not os.path.exists(pac): return None, None
    times, ms = [], set()
    for n, p in walk(open(pac, "rb").read()):
        if n.startswith("score_%s_0" % M) and n.endswith("_ch1.scd"):
            c = scd.parse(p); ms.add(struct.unpack_from("<i", p, 0x14)[0])
            times += [scd.sec(r["tick"], c) for r in c["recs"] if r["type"] == 0]
    if not times: return None, None
    return np.unique(np.round(np.array(times), 3)), sorted(ms)


def at(env, base, ks):
    """mean envelope at the notes shifted by each k (1/R s); nan where < 80 % of the notes fall inside the stream"""
    idx = base[None, :] + np.asarray(ks)[:, None]; ok = (idx >= 0) & (idx < len(env))
    v = np.where(ok, env[np.clip(idx, 0, len(env) - 1)], 0.0).sum(1) / base.size    # outside the stream counts as the mean
    v[ok.sum(1) < 0.8 * base.size] = np.nan
    return v, ok.all(1)


def anchored(base):
    row, info = np.full(len(S), np.nan), {}
    for j, s in enumerate(S):
        v, inside = at(E[s], base, range(-5, 6))
        if np.isnan(v).all(): continue
        d = int(np.nanargmax(v)); row[j] = v[d]; info[s] = (d - 5, bool(inside[d]))
    return row, info


def slide_peak(s, base):
    ks = np.arange(int(-5.0 * R) - base[0], int(30.0 * R) - base[0] + 1)      # notes from -5 s .. +30 s of the header
    v, _ = at(E[s], base, ks)
    return int(ks[int(np.nanargmax(v))])


MAP = list(csv.DictReader(open("/o/audio/music_stream_map.csv", encoding="utf-8")))
songs = sorted({int(r["music"]) for r in MAP if int(r["music"]) < 6000} | {int(m) for m in sys.argv[1:]})
known = {int(r["music"]): int(r["stream"]) for r in MAP
         if r.get("by") == "cue id" and int(r["music"]) < 6000}                      # the game's own link (music_streams_match.py)
rows, meta = {}, {}
for m in songs:
    times, ms = chart("%04d" % m)
    if times is None: continue
    h = float(np.median(ms)) / 1000; base = np.round((times + h) * R).astype(int)
    row, info = anchored(base)
    if np.isfinite(row).sum() < 2: continue                                      # no stream as long as this chart
    rows[m] = row
    meta[m] = dict(notes=len(times), header_ms=ms, chart_end_s=round(float(times[-1]) + h, 1), h=h, base=base, info=info)
order = list(rows)
A = np.array([rows[m] for m in order])
med = np.nanmedian(A, 0); mad = 1.4826 * np.nanmedian(np.abs(A - med), 0) + 1e-6
Z = (A - med) / mad


def decide(m):
    i, mt = order.index(m), meta[m]
    z = np.where(np.isnan(Z[i]) | np.isnan(A[i]), -np.inf, Z[i])
    top = []
    for j in np.argsort(-z):
        if z[j] < CAND and len(top) >= 3: break
        s = S[j]; d, inside = mt["info"][s]; pk = slide_peak(s, mt["base"])
        top.append(dict(stream=s, score=round(float(z[j]), 2), anchored=round(float(A[i][j]), 3), c=round(mt["h"] + d / R, 2),
                        inside=inside, slide_peak_c=round(mt["h"] + pk / R, 2), at_header=abs(pk - d) <= 5,
                        dur_s=round(len(E[s]) / R, 1)))
    cands = [t["stream"] for t in top if t["score"] >= CAND and t["at_header"]]
    return (cands[0] if len(cands) == 1 else None), cands, top


ok, bad, und = 0, [], []
for m, s in known.items():
    if m not in rows: continue
    p, cands, top = decide(m)
    if p is None: und.append(dict(music=m, named=s, candidates=cands))
    elif p == s: ok += 1
    else: bad.append(dict(music=m, named=s, picked=p, top=[(t["stream"], t["score"], t["at_header"]) for t in top[:3]]))
for M in sys.argv[1:]:
    m = int(M)
    if m not in rows: print(json.dumps(dict(music=M, error="no note chart"))); continue
    p, cands, top = decide(m)
    print(json.dumps(dict(music=M, stream=p, candidates=cands, cue_id_stream=known.get(m), top=top[:4],
                          **{k: meta[m][k] for k in ("notes", "header_ms", "chart_end_s")})), flush=True)
print(json.dumps(dict(self_check=dict(songs=ok + len(bad) + len(und), decided_right=ok, decided_wrong=bad, undecided=len(und),
                                      undecided_cases=und))))
