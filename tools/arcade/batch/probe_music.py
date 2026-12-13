import sys, struct
sys.path.insert(0, "/tools")
from pac_list import parse_arc, unpack_cmp
def walk(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try: L = parse_arc(b)
    except AssertionError: return
    for tag, name, off, size, h in L:
        p = b[off:off + size]
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        yield tag, name, p
        yield from walk(p)
def syms(b):
    p = 0x0C; out = {}
    while b[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4); p += 36
        out[b[noff:b.index(b"\0", noff)].decode()] = (doff, dsz)
    return out
for tag, name, p in walk(open("/g/common/common.pac.arcade", "rb").read()):
    if name.startswith("live_datas"):
        S = syms(p); print(name, {k: v for k, v in S.items()})
        doff, dsz = S["s_music_datas"]; d = p[doff:doff + dsz]
        # music id 20 record: search int 20 followed by plausible data, with 865.0 at +0x80
        for k in range(0, len(d) - 0x84, 4):
            if struct.unpack_from("<f", d, k + 0x80)[0] == 865.0: print("865 rec at", hex(k), struct.unpack_from("<8i", d, k))
        break
print("--- records (stride 0xc8)")
for r in range(0, 40):
    k = r * 0xc8
    ints = struct.unpack_from("<4i", d, k); fl = [round(x, 3) for x in struct.unpack_from("<12f", d, k + 0x68)]
    print(ints, fl)
