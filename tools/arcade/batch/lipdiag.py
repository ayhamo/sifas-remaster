"""Lip clock diagnosis: top lags overall and per member (which SIFAS char agrees with which arcade slot track).
Args: <music> <lineup> — reads /o/songs/<music>/sifas_lip.txt"""
import sys, struct, os
sys.argv = [sys.argv[0], sys.argv[1], "/tmp/x", sys.argv[2], "-", "char"]
src = open("/t/arc_face.py").read().split("# ---- lip clock")[0]
exec(src)
NAME2IDX = {"a": 1, "i": 2, "u": 3, "e": 4, "o": 5, "n": 6}
sif = {}
for line in open(f"/o/songs/{SONG}/sifas_lip.txt"):
    f = line.split(); sif.setdefault(int("".join(c for c in f[0] if c.isdigit())), []).append((float(f[2]), NAME2IDX.get(f[5].lower(), -1)))
def lags(on, ao):
    d = [st - a for st, k in on for a, ka in ao if ka == k and -60 < st - a < 60]
    h, e = np.histogram(d, bins=np.arange(-60, 60.001, 1 / 60)); top = np.argsort(h)[::-1][:3]
    return [(round(float(e[i] + 1 / 120), 2), int(h[i])) for i in top]
allon = [x for v in sif.values() for x in v]; allao = sorted({(c[0], c[2]) for v in arc_clips.values() for c in v})
print("all members, any arcade track:", lags(allon, allao))
print("sub 1 (everyone) only:", lags(allon, [(s / FPS, VOWEL[v][0]) for s, d, v in lipsubs.get(1, []) if v in VOWEL]))
for cid in sorted(sif):
    row = []
    for slot, a in enumerate(LINEUP, 1):
        ao = [(s / FPS, VOWEL[v][0]) for s, d, v in lipsubs.get(slot + 1, []) if v in VOWEL]
        row.append((sid(a), lags(sif[cid], ao)[0][1]))
    print("SIFAS", cid, "onsets", len(sif[cid]), "best slot tracks (char, votes):", sorted(row, key=lambda x: -x[1])[:3])
print("subs present:", sorted(lipsubs), {k: len(v) for k, v in lipsubs.items()})
