import sys, os, struct, collections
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
def pofs(b):
    # pointer locations from POF0
    i = b.find(b"POF0"); n = struct.unpack_from("<I", b, i+4)[0]
    cnt = struct.unpack_from("<I", b, i+12)[0]
    return set(struct.unpack_from("<%dI" % cnt, b, i+16))
stat = collections.Counter(); out = open("/o/survey.txt", "w")
for cdir in sorted(os.listdir("/g/chr")):
    if not cdir.startswith("c"): continue
    for ser in sorted(os.listdir("/g/chr/" + cdir)):
        pac = "/g/chr/%s/%s/%s.pac" % (cdir, ser, ser)
        if not os.path.exists(pac): continue
        try: dyn = arc(arc(open(pac, "rb").read())["dynamics"])
        except Exception as e: print(cdir, ser, "ERR", e, file=out); continue
        for n in sorted(dyn):
            if not n.startswith("collision_data"): continue
            b = dyn[n]; S = syms(b); P = pofs(b)
            cs = lambda o: b[o:b.index(b"\0", o)].decode(errors="replace")
            lo, cnt = struct.unpack_from("<QI", b, S["s_hit_data"][0])
            print("==", cdir, ser, n, cnt, file=out)
            for k in range(cnt):
                e = lo + 32 * k
                nm, cid, code, dp = struct.unpack_from("<QQQQ", b, e)
                size = {o: s for o, s in S.values()}.get(dp, -1)
                ptrs = [(x - dp, cs(struct.unpack_from("<Q", b, x)[0])) for x in sorted(P) if dp <= x < dp + size]
                print("  %-14s id=%3d code=%5d size=%4d ptrs=%s" % (cs(nm), cid, code, size, ptrs), file=out)
                stat[(code, size)] += 1
for k, v in sorted(stat.items()): print(k, v, file=out)
