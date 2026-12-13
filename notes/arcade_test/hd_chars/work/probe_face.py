import sys, struct; sys.path[:0] = ["/o/work/deps", "/t", "/dc"]
from pac_list import parse_arc, unpack_cmp
from bmar_dump import chunks, parse
import bmar_dump as B
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
def parts(b): return {tag: b[8 + off:8 + off + size] for tag, _n, off, size, _h in parse_arc(b[8:])}
top = arc(open("/g/chr/c01/c01.pac", "rb").read())
mdl = arc(top["model.pac"][1])["mod_01_honoka"][1]
bmt = dict(chunks(parts(mdl)["BMT"]))["BMT"]
print("BMT n", len(list(parse_arc(bmt))))
d4 = arc(open("/g/chr/c01/d004/d004.pac","rb").read())
print("d004 top:", list(d4.keys()))
mot = arc(top["motion.pac"][1])
for n in sorted(mot):
    if "facial" not in n or mot[n][1][:4] != b"BMAR": continue
    p = parts(mot[n][1])["BMA"]
    ch = list(chunks(p))
    tags = [t for t,_ in ch]
    i = tags.index("ANMS")
    a = ch[i][1]; tbl, cnt = struct.unpack_from("<QH", a, 0)
    rows = []
    for k in range(cnt):
        nm, chans, h, x, y = struct.unpack_from("<QQIHH", p, tbl + 24*k)
        node = p[nm:p.index(b"\0", nm)].decode()
        keys, vals, nk, kind = struct.unpack_from("<QQII", p, chans)
        fr = [struct.unpack_from("<f", p, keys+12*j)[0] for j in range(nk)]
        vv = [struct.unpack_from("<f", p, vals+4*j)[0] for j in range(nk)]
        rows.append((node, x, y, kind, [round(f) for f in fr], [round(v,2) for v in vv]))
    m = B.parse_motion(mot[n][1]) if "ANSK" in tags else {"tracks": {}}
    print(n, rows, "ANSK nodes:", {k: {c: len(v) for c, v in t.items()} for k, t in m["tracks"].items()})
