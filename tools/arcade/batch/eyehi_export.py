"""Teary-eye shimmer (arcade facial clip 400 "eyehinoise", anim 1400) -> eyehinoise.txt for ArcHd (arcade head).

usage: bash notes/arcade_test/hd_chars/work/run.sh <abs path of this file> <out file (absolute host path)>

The clip moves only the 6 eye-highlight nodes Bip001_eyeHi_{R,L}_{A,B,C}_ctl (BMA ANSK node tracks, no morph), 40 frames at
60 fps; the Aqours (c11-c19) and Saint Snow (c21 / c22) characters have it, the muse ones do not (so the arcade plays nothing
for them: cffa0 finds no pool slot). When it plays and how (arc_face.py T lines): scene_chara record type 17
enableTearyEyes -> 13ddf0, clip time 0, full weight, speed = the record's float, looping (anim flag 0x20 -> the player's loop
byte, cf440 / c9b90; c9b20 wraps the time), off at the record end (13dec0).
Values per node and frame 0..length (the last one = the wrap point), sampled with the exe sampler (arc_sample.sample_track:
linear, rotations as the dance sampler 34de90), in Unity local space as hd_export.py's facial_clips poses: t' = M t (M = the
export_arc axis map), q' = (x, -z, y, w), s' = (sx, sz, sy). A channel the clip does not key is flagged 0 in the N line and
written as zeros (the node keeps its bind value there).
Lines:  N c<SIFAS id> <node name> <frames> <fps> <channels: t q s present as 1 / 0>
        then <frames> lines: px py pz qx qy qz qw sx sy sz (missing channels: zeros, not used)
"""
import os
import struct
import sys

sys.path[:0] = ["/o/work/deps", "/deps", "/t", "/dc", "/ab", "/bp"]
import numpy as np  # noqa: E402

import export_arc as E  # noqa: E402
from arc_sample import sample_track  # noqa: E402
from pac_list import parse_arc, unpack_cmp  # noqa: E402
from bmar_dump import chunks  # noqa: E402

OUT = sys.argv[1]
M = np.array([[-1.0, 0, 0], [0, 0, 1], [0, -1, 0]])
sid = lambda a: a + 90 if a > 10 else a   # arcade id -> SIFAS member id (c11 Chika = 101, c21 Sarah = 111, c22 Leah = 112)


def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}


lines, summary = [], []
for c in range(1, 23):
    p = "/g/chr/c%02d/c%02d.pac" % (c, c)
    if not os.path.exists(p): continue
    mot = arc(arc(open(p, "rb").read())["motion.pac"][1])
    n = next((k for k in mot if "_facial_400" in k), None)
    if n is None: continue
    b = mot[n][1]
    body = dict(chunks({tag: b[8 + o:8 + o + s] for tag, _x, o, s, _h in parse_arc(b[8:])}["BMA"]))
    fps, ln = struct.unpack_from("<ff", body["ANHD"], 4)
    nfr = int(round(ln)) + 1   # frames 0..length: the time wraps at length (c9b20), so the last sample is the wrap point
    m = E.B.parse_motion(b)
    for node, tr in sorted(m["tracks"].items()):
        has = [k in tr for k in (0, 3, 2)]
        T = sample_track(tr[0], nfr, False) @ M.T if has[0] else np.zeros((nfr, 3))
        if has[1]:
            q = sample_track(tr[3], nfr, True, slerp=True); Q = np.stack([q[:, 0], -q[:, 2], q[:, 1], q[:, 3]], 1)
        else: Q = np.zeros((nfr, 4))
        S = sample_track(tr[2], nfr, False)[:, [0, 2, 1]] if has[2] else np.zeros((nfr, 3))
        lines.append("N c%d %s %d %g %d %d %d" % (sid(c), node, nfr, fps, *map(int, has)))
        for f in range(nfr):
            lines.append(" ".join("%.6g" % x for x in np.concatenate([T[f], Q[f], S[f]])))
        summary.append((c, node, {k: len(v) for k, v in tr.items()}, float(np.ptp(S, 0).max()) if has[2] else 0.0))
open(OUT, "w").write("\n".join(lines) + "\n")
for s in summary: print("c%02d %-22s keys %s scale range %.3f" % s)
print("wrote", OUT, len(summary), "node tracks")
