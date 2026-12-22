import struct, lzma
G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")
def unpack_cmp(b):
    us = struct.unpack_from("<I", b, 12)[0]; s = b[16:]
    return lzma.decompress(s[:5] + struct.pack("<Q", us) + s[5:], format=lzma.FORMAT_ALONE)
def recs(b, base=0):
    n = struct.unpack_from("<H", b, base + 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, base + 0x30)
    r = base + ((0x30 + 4 * n + 31) // 32 * 32); out = []
    for i in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        name = b[r + 0x14:r + 0x14 + nl - 1].decode("latin1"); r += 0x14 + nl
        while len(out) + 1 < n and r < base + offs[0] and b[r] == 0: r += 1
        s = base + offs[i]; size, hl = struct.unpack_from("<IH", b, s)
        out.append((name, s + hl, size))
    return out
def tree(b, path="", out=None, depth=0):
    if out is None: out = []
    if b[:8] == b"cmp\0lzma": b = unpack_cmp(b)
    out.append((path, b[:8], len(b), b))
    if b[:4] == b"ARC\0":
        for n, p, z in recs(b): tree(b[p:p+z], path + "/" + n, out, depth+1)
    elif b[:4] == b"BMAR":
        bb = b[8:]
        for n, p, z in recs(bb): tree(bb[p:p+z], path + "/" + n, out, depth+1)
    elif False:
        for n, p, z in recs(b, 8): tree(b[8+p-8+8:8+p-8+8+z] if False else b[8+p:8+p+z] if False else b[p:p+z], path + "/" + n, out, depth+1)
    return out
