"""Saint Snow hand props: per member (c21, c22) every live acb in chr/cNN/cNN.pac motion.pac, the ACGP command types it holds
(24-29 = accessory attach / detach / trail, arc_props.py), and what accessory.pac holds. Compared with c11 (Aqours) and c01.
Run: bash tools/arcade/batch/drun.sh <abs path>/ss_props.py"""
import collections, re, sys
sys.path.insert(0, "/t")
import arc_props as A  # noqa: E402

for cc in ("c21", "c22", "c11", "c01"):
    top = A.arc(open(f"/g/chr/{cc}/{cc}.pac", "rb").read())
    print("==", cc, "top entries", sorted(top)[:40])
    acc = top.get("accessory.pac")
    if acc:
        print("  accessory.pac:", sorted(A.arc(acc[1]).keys()))
    else:
        print("  accessory.pac: none")
    tot = collections.Counter()
    for n, (t, b) in sorted(A.arc(top["motion.pac"][1]).items()):
        if t != "acb" or not re.search(r"_live_", n):
            continue
        try:
            c = collections.Counter(ty for fr, ty, _ in A.acgp(b))
        except AssertionError:
            c = collections.Counter({"noACGP": 1})
        p = {k: v for k, v in c.items() if isinstance(k, int) and 24 <= k <= 29}
        tot.update(p)
        if cc in ("c21", "c22") or p:
            print("  ", n, dict(c), "props:", p or "none")
    print("  prop commands total", dict(tot))

# The Aqours / Saint Snow dances are in the per-song packs live/<music>/cNN_<music>.pac (not in cNN.pac's motion.pac):
# every acb found anywhere inside, its ACGP command types.
import os
for cc in ("c21", "c22", "c11"):
    tot = collections.Counter(); songs = []
    for m in sorted(os.listdir("/g/live")):
        f = f"/g/live/{m}/{cc}_{m}.pac"
        if not os.path.exists(f):
            continue
        songs.append(m)
        for tag, n, p in __import__("pac_syms").walk(open(f, "rb").read()):
            if p[:4] == b"ACGP":
                c = collections.Counter(ty for fr, ty, _ in A.acgp(p))
                pr = {k: v for k, v in c.items() if 24 <= k <= 29}
                tot.update(pr)
                if cc != "c11" or pr:
                    print("  ", cc, m, n, dict(c), "props:", pr or "none")
    print("==", cc, "songs", songs, "prop commands total", dict(tot))
