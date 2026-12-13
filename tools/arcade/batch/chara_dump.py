"""All scene_chara records of one sub (diagnostic). Args: <music> <sub> [lag=1.917]; times are SIFAS seconds."""
import sys, struct, os
sys.path.insert(0, "/tools"); sys.path.insert(0, "/bp")
from pac_list import parse_arc, unpack_cmp
import btl
S, SUB = sys.argv[1], int(sys.argv[2]); LAG = float(sys.argv[3]) if len(sys.argv) > 3 else 1.917
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
pac = f"/g/live/{S}/{S}.pac.arcade"
if not os.path.exists(pac): pac = f"/g/live/{S}/{S}.pac"
tl = arc(arc(open(pac, "rb").read())["timeline.pac"][1])
C = btl.parse(tl["scene_chara_%s_00.btlb" % S][1])
rows = []
for tr in C["tracks"]:
    if tr["sub"] != SUB: continue
    for fl, ri in tr["pairs"]:
        if not fl: continue
        s, d, k, pay = C["recs"][ri][:4]
        rows.append((s / 60 + LAG, (s + d) / 60 + LAG, tr["kind"], k, pay.hex()))
for r in sorted(rows): print("%7.2f %7.2f tk%-3d k%-3d %s" % r)
