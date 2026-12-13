"""Arcade's own thumb tip (Thumb3, Thumb4) nearest distance to the index finger bones over a whole dance, in cm (arcade
units x 100). Diagnostic for the thumb clipping on SIFAS. Args: <music 4-digit> <arcade char id>"""
import sys
sys.path.insert(0, "/deps"); sys.path.insert(0, "/tools"); sys.path.insert(0, "/t")
import numpy as np
song, ch = sys.argv[1], int(sys.argv[2])
sys.argv = ["arc_dance.py", song, "/tmp", str(ch)]
import arc_dance as A

cc = "c%02d" % ch
_, model = A.find(f"/g/chr/{cc}/{cc}.pac", "mdl")
nodes = A.arc_nodes(model)
idx = {nd["name"]: i for i, nd in enumerate(nodes)}
for nd in nodes: nd["parent"] = idx.get(nd["pname"], -1)
_, dpac = A.find(f"/g/live/{song}/{cc}_{song}.pac", "mot")
mot = A.B.parse_motion(dpac)
nfr = int(round(mot["frames"]))
wq, wp = {}, {}


def world(i):
    if i in wp: return
    nd = nodes[i]; tr = mot["tracks"].get(nd["name"], {})
    lq = A.sample_track(tr[3], nfr, True) if 3 in tr else np.tile(A.qeuler(nd["r"]), (nfr, 1))
    lt = A.sample_track(tr[0], nfr, False) if 0 in tr else np.tile(np.array(nd["t"], float), (nfr, 1))
    p = nd["parent"]
    if p < 0: wq[i], wp[i] = lq, lt; return
    world(p); wq[i] = A.qmul(wq[p], lq); wp[i] = wp[p] + A.qrot(wq[p], lt)


def seg(p, a, b):
    ab = b - a; k = np.clip(((p - a) * ab).sum(1) / np.maximum((ab * ab).sum(1), 1e-12), 0, 1)[:, None]
    return np.linalg.norm(p - (a + ab * k), axis=1)


for S in ("Left", "Right"):
    P = lambda n: (world(idx["Bip001_" + S + "Hand" + n]), wp[idx["Bip001_" + S + "Hand" + n]])[1]
    d = np.full(nfr, 1e9)
    for t in ("Thumb3", "Thumb4"):
        for k in (1, 2, 3):
            d = np.minimum(d, seg(P(t), P("Index%d" % k), P("Index%d" % (k + 1))))
    d *= 100
    print(S, "thumb-index cm: min %.2f p1 %.2f p5 %.2f median %.2f, below 0.7: %d / %d" % (d.min(), *np.percentile(d, [1, 5, 50]), (d < 0.7).sum(), nfr))
