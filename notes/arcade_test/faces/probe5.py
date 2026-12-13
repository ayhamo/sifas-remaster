"""Probe 5: dump common.pac.arcade character_common.pac facial_datas.bin / facial_preset_datas.bin (read-only)."""
import sys, struct, re
sys.path.insert(0, "/tools")
from pac_list import parse_arc, unpack_cmp
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
cc = arc(arc(open("/g/common/common.pac.arcade", "rb").read())["character_common.pac"][1])
for fn in ("facial_datas.bin", "facial_preset_datas.bin"):
    b = cc[fn][1]; open("/w/" + fn, "wb").write(b)
    p = 0x0C
    while b[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4)
        name = b[noff:b.index(b"\0", noff)].decode(); p += 12 + 0x18
        if name.startswith("bl::"): continue
        print("==", fn, name, hex(doff), dsz)
        d = b[doff:doff + dsz]
        for r in range(0, dsz, 16):
            print(f"   +{r:04x} {d[r:r+16].hex(' ')}  {struct.unpack_from('<4i', (d+bytes(16)), r)}")
    print("strings", [(m.start(), m.group()) for m in re.finditer(rb"[ -~]{3,}", b) if m.group() not in (b"SYM", b"DATA")][:200])
