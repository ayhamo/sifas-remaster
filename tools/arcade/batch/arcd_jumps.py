"""Diagnostic: per bone, frame-to-frame rotation jumps in an .arcd (world delta quats). Args: <arcd file> [deg=15]"""
import sys, struct, numpy as np

def _rb(path):
    """plain bytes of a data file, plain or packed (SZPK: tools/arcade/szpack.py, the player's PackedFile.cs format)"""
    b = open(path, "rb").read()
    if b[:4] != b"SZPK": return b
    import os, sys
    d = os.path.dirname(os.path.abspath(__file__))
    while not os.path.isfile(os.path.join(d, "tools", "arcade", "szpack.py")) and os.path.dirname(d) != d: d = os.path.dirname(d)
    sys.path.insert(0, os.path.join(d, "tools", "arcade")); import szpack
    return szpack.unpack_bytes(b)

b = _rb(sys.argv[1]); lim = float(sys.argv[2]) if len(sys.argv) > 2 else 15
assert b[:4] == b"ARCD"; ver, nfr, fps, leg, hy, fb = struct.unpack_from("<iiffff", b, 4); p = 28 + (24 if ver >= 4 else 0)   # v4+: 6 arm lengths
nb = struct.unpack_from("<i", b, p)[0]; p += 4; names = []
for _ in range(nb):
    s = []
    for _k in range(4):
        n = b[p]; s.append(b[p + 1:p + 1 + n].decode()); p += 1 + n
    p += 12 + (12 if ver >= 3 else 0) + (4 if ver >= 5 else 0); names.append(s[0])   # dir, v3 side, v5 bind length
p += nfr * (12 + 24 + (60 if ver >= 4 else 0))   # hips, feet, v4+ anchors (ArcDance.Load0)
Q = np.frombuffer(b, "<i2", nfr * nb * 4, p).reshape(nfr, nb, 4) / 32767.0
Q /= np.linalg.norm(Q, axis=2, keepdims=True)
d = np.abs((Q[1:] * Q[:-1]).sum(2)).clip(0, 1); ang = np.degrees(2 * np.arccos(d))
for i, n in enumerate(names):
    big = np.where(ang[:, i] > lim)[0]
    if len(big) or "Hand" in n and "1" not in n[-1:]:
        print("%-22s max %6.1f deg/frame at f%-5d  frames>%g: %d %s" % (n, ang[:, i].max(), ang[:, i].argmax() + 1, lim, len(big), (big[:8] + 1).tolist()))
