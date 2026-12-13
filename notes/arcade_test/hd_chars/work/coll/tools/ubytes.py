"""ubytes.py <member> <series> <unit substr>: unit record bytes +0x11c..+0x128 (+0x120: the cloth's limit level, f83e0)."""
import sys, struct
sys.path.insert(0, "/s"); sys.path.insert(0, "/t")
from phys_export import arc, syms
mid, ser, want = int(sys.argv[1]), sys.argv[2], sys.argv[3]
dyn = arc(arc(open("/g/chr/c%02d/%s/%s.pac" % (mid, ser, ser), "rb").read())["dynamics"])
for n in sorted(dyn):
    if not n.startswith("dynamics_data_"): continue
    b = dyn[n]; S = syms(b); lo, cnt = struct.unpack_from("<QI", b, S["s_dynamics_data"][0]); cs = lambda o: b[o:b.index(b"\0", o)].decode()
    for k in range(cnt):
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]; name = cs(struct.unpack_from("<Q", b, u + 8)[0])
        if want in name: print(name, "%x" % struct.unpack_from("<I", b, u)[0], b[u + 0x11c:u + 0x128].hex(" "))
