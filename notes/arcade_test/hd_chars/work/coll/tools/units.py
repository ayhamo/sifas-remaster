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
top = arc(open(("/g/chr/%s/%s/%s.pac" % (cn, ser, ser)) if ser != "-" else ("/g/chr/%s/%s.pac" % (cn, cn)), "rb").read()); dyn = arc(top.get("dynamics") or top["dynamics.pac"])
for n in sorted(dyn):
    b = dyn[n]; S = syms(b); print("==", n, len(b)); cs = lambda o: b[o:b.index(b"\0", o)].decode(errors="replace")
    if n.startswith("collision"):
        lo, cnt = struct.unpack_from("<QI", b, S["s_hit_data"][0])
        for k in range(cnt):
            nm = struct.unpack_from("<Q", b, lo + 32 * k)[0]; cid, pri = struct.unpack_from("<ii", b, lo+32*k+8)
            print("  hit %-16s id=%d pri=%d code=%x" % (cs(nm), cid, pri, struct.unpack_from("<I", b, lo+32*k+16)[0]))
        continue
    lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0])
    for k in range(cnt):
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
        typ, = struct.unpack_from("<I", b, u); name = cs(struct.unpack_from("<Q", b, u + 8)[0])
        sp, sn = struct.unpack_from("<QI", b, u + 0x10); P = u + 0x1c
        m = b[P + 0x80:P + 0x100]
        hdr = struct.unpack_from("<7I", b, u)
        print("  unit %-22s type=%x sn=%d hdr=%s mask=%s" % (name, typ, sn, [hex(x) for x in hdr], {i: m[i] for i in range(128) if m[i]}))
        print("     P:", " ".join("%.4g" % x for x in struct.unpack_from("<32f", b, P)))
        if typ == 7 or "--full" in sys.argv:
            print("     raw strand area:", sp, sn, b[sp:sp+64].hex(" "))
