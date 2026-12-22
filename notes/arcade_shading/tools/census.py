# census of the outfit .mad materials over every chr/cNN/dNNN/dNNN.pac: shader names, flags, texture slots, param names
import sys, struct, glob, collections, os
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts"))
from arclib import G, tree
from madlib import parse_mad
sh, fl, slots, prms, wrap = collections.Counter(), collections.Counter(), collections.Counter(), collections.Counter(), collections.Counter()
ex = {}
for f in sorted(glob.glob(f"{G}/chr/c*/d*/d*.pac")):
    for p, m, n, d in tree(open(f, "rb").read()):
        if m[:4] != b"mad\0":
            continue
        omat = struct.unpack_from("<I", d, 0x18)[0]
        for i, mt in enumerate(parse_mad(d)):
            r = d[omat + 0x60 * i: omat + 0x60 * (i + 1)]
            m8, mc, v10 = struct.unpack_from("<III", r, 8)
            fl[(hex(m8), hex(mc), hex(v10), r[0x1c:0x20].hex(), r[0x28])] += 1
            for ps in mt["passes"]:
                sh[ps["sh"]] += 1
                ex.setdefault(ps["sh"], f"{os.path.basename(f)} {mt['name']}")
                for t in ps["tex"]:
                    slots[(t[0], t[2][24:28])] += 1
                for q in ps["prm"]:
                    prms[q[0]] += 1
for k, v in sh.most_common(): print("sh", k, v, ex[k])
for k, v in fl.most_common(): print("fl", k, v)
for k, v in slots.most_common(): print("slot", k, v)
for k, v in prms.most_common(): print("prm", k, v)
