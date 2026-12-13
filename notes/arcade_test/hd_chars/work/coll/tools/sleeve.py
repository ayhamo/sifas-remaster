# Dump PhysicsUnitSleeve (type 9) unit records: arm-driven root params (FUN_1400fa8e0 / fa2d0 / fb580 / faa00).
import sys, struct
b = open(sys.argv[1], "rb").read()
def syms(b):
    p = 0x0C; out = {}
    while b[p:p + 4] == b"SYM\0":
        sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4)
        out[b[noff:b.index(b"\0", noff)].decode()] = (doff, dsz); p += 12 + sz
    return out
cs = lambda o: b[o:b.index(b"\0", o)].decode(errors="replace") if 0 < o < len(b) else "-"
S = syms(b); lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0])
for k in range(cnt):
    u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
    typ, = struct.unpack_from("<I", b, u); name = cs(struct.unpack_from("<Q", b, u + 8)[0])
    sp, sn = struct.unpack_from("<QI", b, u + 0x10)
    if (typ & 0xffffff) != 9 and "--all" not in sys.argv: continue
    print("== unit", name, "type %x" % typ, "strands", sn)
    print("  +11d..+121:", b[u+0x11d:u+0x122].hex(" "), " +121 per strand:", b[u+0x121:u+0x121+sn].hex(" "))
    print("  +140 flags %02x %02x" % (b[u+0x140], b[u+0x141]), "raw 140..170:", b[u+0x140:u+0x16c].hex(" "))
    for o in (0x148, 0x150, 0x158):
        print("  +%x bone:" % o, cs(struct.unpack_from("<Q", b, u + o)[0]))
    print("  +160 x=%.4g  +168 ang=%.4g deg" % (struct.unpack_from("<f", b, u + 0x160)[0], struct.unpack_from("<f", b, u + 0x168)[0]))
    for s in range(sn):
        f = struct.unpack_from("<9f", b, u + 0x16c + 0x24 * s)
        bp, bn = struct.unpack_from("<QI", b, sp + 272 * s)
        print("  strand %d (%s..): kElDn %.4g kElUp %.4g kAzA %.4g kAzB %.4g  e0 %.4g e1 %.4g e2 %.4g deg  t1 %.4g t2 %.4g" % ((s, cs(struct.unpack_from("<Q", b, bp)[0])) + f))
