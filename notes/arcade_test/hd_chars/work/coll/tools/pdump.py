"""pdump.py <member> <series> <unit substr>: per bone, the merged P (eb880: bone over strand record +0xc over unit P):
shape, stretch range, angle limits (deg), gain, force, flags80. ll3.exe ec9d0 / eb880, ARC_COLLISION.md 3c."""
import sys, struct
sys.path.insert(0, "/s"); sys.path.insert(0, "/t")
from phys_export import arc, syms
mid, ser, want = int(sys.argv[1]), sys.argv[2], sys.argv[3]
dyn = arc(arc(open("/g/chr/c%02d/%s/%s.pac" % (mid, ser, ser), "rb").read())["dynamics"])
def rd(b, o):
    f = lambda k: struct.unpack_from("<f", b, o + k)[0]
    return dict(fr=struct.unpack_from("<b", b, o)[0], nd=struct.unpack_from("<b", b, o + 1)[0], **{"f%x" % k: f(k) for k in range(4, 0x64, 4)},
                fl=list(struct.unpack_from("<10b", b, o + 0x80)))
def merge(c, p):   # eb880(out, child, parent)
    m = {}
    m["fr"] = c["fr"] if c["fr"] >= 0 else p["fr"]; m["nd"] = c["nd"] if c["nd"] >= 0 else p["nd"]
    for k in range(4, 0x2c, 4): m["f%x" % k] = c["f%x" % k] if c["f%x" % k] >= 0 else p["f%x" % k]
    m["f2c"] = c["f2c"] if c["f2c"] >= -1 else p["f2c"]
    for k in (0x30, 0x34): m["f%x" % k] = c["f%x" % k] if c["f%x" % k] >= -10 else p["f%x" % k]
    for k in (0x38, 0x3c): m["f%x" % k] = c["f%x" % k] if c["f%x" % k] >= 0 else p["f%x" % k]
    for k in (0x40, 0x44, 0x48): m["f%x" % k] = c["f%x" % k] if c["f%x" % k] > -90 else p["f%x" % k]
    for k in (0x4c, 0x50, 0x54, 0x58, 0x5c, 0x60): m["f%x" % k] = c["f%x" % k] if c["f%x" % k] < 90 else p["f%x" % k]
    m["fl"] = [0 if (a < 0 or b < 0) else (a | b) for a, b in zip(c["fl"], p["fl"])]
    return m
def show(tag, m):
    print("  %-40s in %.2f dc %.2f sh %.3f gn %.3f fo %.4f P18 %.3f | str %.2f..%.2f | min %5.1f %5.1f %5.1f max %5.1f %5.1f %5.1f | v58 %g %g %g | fl %s" % (
        tag, m["f4"], m["f8"], m["fc"], m["f10"], m["f14"], m["f18"], m["f38"], m["f3c"], m["f40"], m["f44"], m["f48"], m["f4c"], m["f50"], m["f54"],
        m["f58"], m["f5c"], m["f60"], "".join("%02x" % (x & 255) for x in m["fl"])))
for n in sorted(dyn):
    if not n.startswith("dynamics_data_"): continue
    b = dyn[n]; S = syms(b); size = {o: s for o, s in S.values()}
    lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0])
    cs = lambda o: b[o:b.index(b"\0", o)].decode()
    for k in range(cnt):
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]; typ, = struct.unpack_from("<I", b, u)
        name = cs(struct.unpack_from("<Q", b, u + 8)[0])
        if want not in name: continue
        sp, sn = struct.unpack_from("<QI", b, u + 0x10); U = rd(b, u + 0x1c)
        print(name, "type %x" % typ); show("UNIT", U)
        if typ in (0, 8):
            for j in range(sn): show(cs(struct.unpack_from("<Q", b, sp + 264 * j)[0]), merge(rd(b, sp + 264 * j + 8), U))
            continue
        ss = size.get(sp, 272 * sn) // sn
        for s in range(sn):
            bp, bn = struct.unpack_from("<QI", b, sp + ss * s); St = merge(rd(b, sp + ss * s + 0xc), U)
            bs = size.get(bp, 264 * bn) // bn
            for j in range(bn): show(cs(struct.unpack_from("<Q", b, bp + bs * j)[0]), merge(rd(b, bp + bs * j + 8), St))
