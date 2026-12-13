# Skirt2 (0x101) units: thigh-driven roots (f8470): record +0x148 root-bone name; +0x150 -> per-strand 24-byte params.
import sys, struct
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
for a in sys.argv[1:]:
    cn, ser = a.split("/")
    dyn = arc(arc(open("/g/chr/%s/%s/%s.pac" % (cn, ser, ser), "rb").read())["dynamics"])
    for n in sorted(dyn):
        if not n.startswith("dynamics_data_"): continue
        b = dyn[n]; cs = lambda o: b[o:b.index(b"\0", o)].decode(errors="replace") if 0 < o < len(b) else "-"
        S = syms(b); lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0])
        for k in range(cnt):
            u = struct.unpack_from("<Q", b, lo + 8 * k)[0]; typ, = struct.unpack_from("<I", b, u)
            if (typ & 0xffffff) != 0x101: continue
            sn = struct.unpack_from("<I", b, u + 0x18)[0]
            nm = cs(struct.unpack_from("<Q", b, u + 8)[0]); p148, p150 = struct.unpack_from("<QQ", b, u + 0x148)
            line = "%s %-18s strands %d  +148=%s" % (a, nm, sn, cs(p148) if p148 else "0")
            if p148 and p150:
                line += "  per strand: " + " | ".join(" ".join("%.3g" % x for x in struct.unpack_from("<6f", b, p150 + 24 * s)) for s in range(sn))
            print(line)
