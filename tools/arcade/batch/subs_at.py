"""Which arcade lip subs / scene_chara subs are active between two SIFAS times. Args: <music> <t0> <t1> [lag=1.917]"""
import sys, struct
sys.path.insert(0, "/tools"); sys.path.insert(0, "/bp")
from pac_list import parse_arc, unpack_cmp
import btl, os
S, t0, t1 = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]); LAG = float(sys.argv[4]) if len(sys.argv) > 4 else 1.917
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
pac = f"/g/live/{S}/{S}.pac.arcade"
if not os.path.exists(pac): pac = f"/g/live/{S}/{S}.pac"
tl = arc(arc(open(pac, "rb").read())["timeline.pac"][1])
L = btl.parse(tl[next(n for n in tl if n.startswith("score_%s_lyrics" % S))][1]); C = btl.parse(tl["scene_chara_%s_00.btlb" % S][1])
f0, f1 = (t0 - LAG) * 60, (t1 - LAG) * 60
for name, P, kinds in (("lip", L, (15,)), ("chara", C, None)):
    act = {}
    for tr in P["tracks"]:
        for fl, ri in tr["pairs"]:
            if not fl: continue
            r = P["recs"][ri]; s, d, k = r[0], r[1], r[2]
            if kinds and tr["kind"] not in kinds: continue
            if s < f1 and s + d > f0: act.setdefault(tr["sub"], []).append((k, round(s / 60 + LAG, 2), round((s + d) / 60 + LAG, 2), struct.unpack_from("<I", r[3])[0] if len(r[3]) >= 4 else None))
    print(name, {k: v[:4] for k, v in sorted(act.items())})
