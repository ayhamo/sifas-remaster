# show the .mad materials of an outfit pack: madshow.py c01 d004
import sys, struct, json
sys.path.insert(0, (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts"))
from arclib import G, tree
from madlib import parse_mad
cc, od = sys.argv[1], sys.argv[2]
f = f"{G}/chr/{cc}/{od}/{od}.pac"
for p, m, n, d in tree(open(f, "rb").read()):
    if m[:4] == b"mad\0":
        print("==", p, n)
        nm = struct.unpack_from("<H", d, 0xa)[0]; omat = struct.unpack_from("<I", d, 0x18)[0]
        for i, mt in enumerate(parse_mad(d)):
            r = d[omat + 0x60 * i: omat + 0x60 * (i + 1)]
            m8, mc, v10 = struct.unpack_from("<III", r, 8)
            print(mt["name"], "m8", hex(m8), "mC", hex(mc), "v10", hex(v10), "b1c", r[0x1c:0x20].hex(), "w20", r[0x20:0x24].hex(), "b28", r[0x28:0x30].hex())
            for ps in mt["passes"]:
                print("   pass", ps["sh"], ps["raw"])
                for t in ps["tex"]: print("      tex", t)
                for q in ps["prm"]: print("      prm", q[0], [round(x, 4) for x in q[1]], q[2])
    elif m[:3] in (b"btx",):
        pass
print([p for p, m, n, d in tree(open(f, "rb").read()) if m[:3] == b"btx"][:80])
