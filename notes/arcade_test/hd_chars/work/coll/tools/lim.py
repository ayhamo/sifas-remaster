import sys, os, struct
sys.path.insert(0, "/t")
from pac_list import parse_arc, unpack_cmp
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: b[o:o + s] for t, n, o, s, h in parse_arc(b)}
def syms(b):
    p = 0x0C; out = {}
    while b[p:p + 4] == b"SYM\0":
        sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4)
        out[b[noff:b.index(b"\0", noff)].decode()] = (doff, dsz); p += 12 + sz
    return out
cn, ser = sys.argv[1], sys.argv[2]
dyn = arc(arc(open("/g/chr/%s/%s/%s.pac" % (cn, ser, ser), "rb").read())["dynamics"])
f = lambda b, o, n: " ".join("%.4g" % x for x in struct.unpack_from("<%df" % n, b, o))
for n in sorted(dyn):
    if not n.startswith("dynamics"): continue
    b = dyn[n]; S = syms(b); cs = lambda o: b[o:b.index(b"\0", o)].decode(errors="replace")
    size = {o: s for o, s in S.values()}
    lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0])
    for k in range(cnt):
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
        typ, = struct.unpack_from("<I", b, u); name = cs(struct.unpack_from("<Q", b, u + 8)[0])
        sp, sn = struct.unpack_from("<QI", b, u + 0x10); P = u + 0x1c
        if typ == 7: continue
        print("UNIT", name, hex(typ), "lim", f(b, P + 0x40, 6), "| mask", b[P+0x80:P+0x90].hex(), b[P+0xc0:P+0x100].hex(), "| 0x64", hex(struct.unpack_from("<I", b, P+0x64)[0]), "0x68", struct.unpack_from("<i", b, P+0x68)[0])
        if typ in (0, 8):
            for j in range(sn):
                bo = sp + 264 * j; print("   bone", cs(struct.unpack_from("<Q", b, bo)[0]), "lim", f(b, bo + 8 + 0x40, 6), "P0-6", f(b, bo+8, 6), "m", b[bo+8+0xc0:bo+8+0x100].hex()[:40])
            continue
        ss = size.get(sp, 272 * sn) // sn if sn else 272
        for s in range(min(sn, 3)):
            so = sp + ss * s; bp, bn = struct.unpack_from("<QI", b, so)
            print("  strand", s, "stride", ss, "lim", f(b, so + 16 + 0x40, 6), "P0-6", f(b, so+16, 6), "m", b[so+16+0xc0:so+16+0x100].hex()[:40])
            bs = size.get(bp, 264 * bn) // bn
            for j in range(bn):
                bo = bp + bs * j; print("     bone", cs(struct.unpack_from("<Q", b, bo)[0]), "lim", f(b, bo + 8 + 0x40, 6), "m", b[bo+8+0xc0:bo+8+0x100].hex()[:40])
