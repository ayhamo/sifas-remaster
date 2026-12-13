"""Arcade brow clips as profiles along the brow, for FaceRig's brow-only shapes on SIFAS heads (user 12-09: "eyebrows are
incorrect"; Kinmirai Happy End 98.5 s Ruby / 99.5 s You glared where the arcade brow only tilts).

Until 12-09 the brow-only shapes were SIFAS eye_facial_015 (sad) / 016 (angry) cut to the brow islands. The arcade's brow mood
clips (230-232 sad up / middle / down, 240-242 anger up / middle / down) move the brow differently in kind: anger_middle tilts the
brow about its middle (inner end down, outer end up, height kept), SIFAS 016 tilts it and lowers it by ~0.15 brow spacing
(notes/overnight/agents_1208/c1m.md: one scale k fits 15 of 54 member x clip pairs). So FaceRig now builds one shape per arcade
clip from the arcade's own movement of that brow, carried onto the SIFAS brow by position along it.

Measure (the c1m one, notes/overnight/c1m/brow_ratio.py): the face mesh of the member's base outfit (the one mesh with morph
texture coordinates), morph deltas from the character's vertex-animation textures (hd_export.py's lookup, arcade axes turned to
SIFAS ones by M). The brow = the vertices the brow morphs move by more than 5 % of their largest move. Per side, u = 0 at the
brow's inner end (smallest |x|) to 1 at its outer end; NB bins; each bin's mean delta in (outwards, up, forwards) divided by D,
the spacing of the two brow centroids. Forwards = towards the brow's inner end's depth (the inner end sits in front of the outer).

Output (one line per member, clip and side; members = SIFAS ids 1-9, 101-109; FaceRig keys by the head's member id):
  P <sifas id> <clip> <side -1 | 1> <NB> <x0 y0 z0 ... x(NB-1) y(NB-1) z(NB-1)>    (outwards, up, forwards) / D per bin centre
usage (run_wt.sh, host venv): brow_profiles.py <out file>"""
import os, sys
sys.path[:0] = ["/o/work/deps", "/t", "/dc", "/o/scripts", "/bp", "/ab"]
import numpy as np
import export_arc as E
from arcade_export import morphs, read_mesh
from bmar_dump import parse

M = np.array([[-1.0, 0, 0], [0, 0, 1], [0, -1, 0]])
NB = 12
CLIPS = [(230, "eyebrow_sad_up"), (231, "eyebrow_sad_middle"), (232, "eyebrow_sad_down"),
         (240, "eyebrow_anger_up"), (241, "eyebrow_anger_middle"), (242, "eyebrow_anger_down")]
MEMBERS = [(s, s if s < 100 else s - 90, "d001" if s < 100 else "d101") for s in list(range(1, 10)) + list(range(101, 110))]


def arcade_face(C, outfit):
    CC = "c%02d" % C
    _n, base = E.find(f"/g/chr/{CC}/{CC}.pac", "mdl"); MOR = morphs(base)
    _n, b = E.find(f"/g/chr/{CC}/{outfit}/{outfit}.pac", "mdl"); model = parse(b)
    faces = []
    for _node, mi, _mat in model["draws"]:
        d = read_mesh(model["meshes"][mi])
        if "extra" in d: faces.append(d)
    assert len(faces) == 1, (C, outfit, len(faces))
    d = faces[0]; P = d["pos"] @ M.T; ex = d["extra"]
    dl = {mn: T[(ex[:, 1] * 64).astype(int), (ex[:, 0] * 128).astype(int), :3] @ M.T for mn, T in MOR.items()}
    mv = np.max([np.linalg.norm(A, axis=1) for mn, A in dl.items() if "_eyebrow_" in mn and "Wink" not in mn], axis=0)
    return P, dl, mv > 0.05 * mv.max()


def profile(P, Dl, brow):
    side = [brow & (np.sign(P[:, 0]) == sg) for sg in (-1, 1)]
    D = float(np.linalg.norm(P[side[0]].mean(0) - P[side[1]].mean(0)))
    out = {}
    for sg, s in zip((-1, 1), side):
        ax = np.abs(P[s, 0]); u = (ax - ax.min()) / (ax.max() - ax.min())
        b = np.minimum((u * NB).astype(int), NB - 1)
        inner = P[s][u < 0.25, 2].mean(); outer = P[s][u > 0.75, 2].mean(); fw = 1.0 if inner > outer else -1.0
        d = Dl[s] * np.array([sg, 1.0, fw]) / D
        prof = np.full((NB, 3), np.nan)
        for k in range(NB):
            if (b == k).any(): prof[k] = d[b == k].mean(0)
        ok = ~np.isnan(prof[:, 0])   # an empty bin (a brow with few vertices): interpolated from its neighbours
        for c in range(3): prof[:, c] = np.interp(np.arange(NB), np.flatnonzero(ok), prof[ok, c])
        out[sg] = prof
    return out


lines = []
for sid, aid, outfit in MEMBERS:
    P, dl, brow = arcade_face(aid, outfit)
    for clip, mor in CLIPS:
        cands = [mn for mn in dl if mn.split("_face_", 1)[-1].startswith(mor)]
        assert len(cands) == 1, (aid, mor, cands)
        pr = profile(P, dl[cands[0]], brow)
        for sg in (-1, 1):
            lines.append("P %d %d %d %d %s" % (sid, clip, sg, NB, " ".join("%.5f" % v for v in pr[sg].ravel())))
        print(sid, clip, cands[0].split("_face_", 1)[-1], "brow verts", int(brow.sum()), "up/1000 inner->outer (side 1):",
              np.round(pr[1][:, 1] * 1000).astype(int).tolist())
open(sys.argv[1], "w").write("# arcade brow clip profiles (tools/arcade/batch/brow_profiles.py)\n" + "\n".join(lines) + "\n")
print(len(lines), "lines ->", sys.argv[1])
