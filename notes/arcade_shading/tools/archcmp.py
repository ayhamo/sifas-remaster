# compare two .arch files (plain or SZPK filter 0) byte for byte, and two arcshade.json files: archcmp.py <a> <b>
import sys, struct, zlib
def rd(p):
    b = open(p, "rb").read()
    if b[:4] == b"SZPK":
        _v, raw, f = struct.unpack_from("<iqi", b, 4)
        assert f == 0
        b = zlib.decompress(b[20:], -15)
    return b
a, b = rd(sys.argv[1]), rd(sys.argv[2])
print(len(a), len(b), "identical" if a == b else "DIFFER at %d" % next((i for i in range(min(len(a), len(b))) if a[i] != b[i]), min(len(a), len(b))))
