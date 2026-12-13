"""Stage the remaining PS4-only costumes as NEW arcade dress numbers (nothing existing is replaced).

  * colour variants  chr/cNN/dBBB/dBBB_v1.pac  -> chr/cNN/dXXX/dXXX.pac, XXX = BBB + 300  (μ's 303-350, Aqours 405-432)
  * Live T-shirts    chr/cNN/d110/d110_vK.pac  -> 1st-3rd, 5th, 6th Live T-shirt = d151, d152, d153, d155, d156
  * Sakura Paint Memories: PS4 chr/cNN/d060 (c01-c09) -> d360. The arcade's own d060 folder holds an unrelated
    card-less school uniform and is left untouched.
Card art (ui/member_card/XXX/mbcCXXX.pac): the PS4 has its own art only for Sakura Paint Memories (its _00 picture
goes into the bg layer, as stage_new.py does). The others reuse the arcade art of the base costume (d110 for the
T-shirts), renamed.

usage: python stage_rest.py PS4_ROOT ARCADE_ROOT OUT
"""
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ps4cos import convert
from stage_new import arc_records, entry, name_hash
import struct

MUSE, AQOURS = range(1, 10), range(11, 20)
TSHIRT = {1: 155, 2: 156, 3: 151, 4: 152, 5: 153}


def plan():
    """(char, PS4 file relative to chr/, new dress, arcade art template dress, PS4 art dress or None)"""
    out = []
    for c in MUSE:
        for b in (3, 9, 23, 27, 50):
            out.append((c, f"c{c:02d}/d{b:03d}/d{b:03d}_v1.pac", b + 300, b, None))
        out.append((c, f"c{c:02d}/d060/d060.pac", 360, 56, 60))
    for c in AQOURS:
        for b in (105, 107, 109, 114, 115, 132):
            out.append((c, f"c{c:02d}/d{b:03d}/d{b:03d}_v1.pac", b + 300, b, None))
        for k, d in TSHIRT.items():
            out.append((c, f"c{c:02d}/d110/d110_v{k}.pac", d, 110, None))
    return out


def mbc(tmpl, ps4, old, new):
    """Rename an arcade card-art pac (old -> new id string); with ps4, put its _00 picture in the bg layer and clear the rest."""
    b = bytearray(tmpl)
    pic = None
    if ps4 is not None:
        for r, nm, off in arc_records(ps4):
            if nm.endswith("_00"):
                s, size = entry(ps4, off); pic = ps4[s:s + size]
        assert pic is not None
    for r, nm, off in arc_records(bytes(b)):
        assert old in nm, (old, nm)
        nn = nm.replace(old, new); assert len(nn) == len(nm)
        b[r + 0x14:r + 0x14 + len(nn)] = nn.encode()
        struct.pack_into("<I", b, r + 8, name_hash(nn))
        s, size = entry(b, off)
        no = struct.unpack_from("<I", b, s + 0x24)[0]
        assert bytes(b[s + no:s + no + len(nm)]) == nm.encode()
        b[s + no:s + no + len(nn)] = nn.encode()
        if pic is not None:
            do = struct.unpack_from("<I", b, s + 0x18)[0]
            if nm.endswith("_bg"):
                pdo = struct.unpack_from("<I", pic, 0x18)[0]
                assert b[s + 8:s + 0x14] == pic[8:0x14] and size - do == len(pic) - pdo, "bg/_00 layout differs"
                b[s + do:s + size] = pic[pdo:]
            else:
                b[s + do:s + size] = bytes(size - do)
    return bytes(b)


def main():
    ps4, arcade, out = sys.argv[1:4]
    for c, src, d, t, art in plan():
        dst = f"{out}/chr/c{c:02d}/d{d:03d}/d{d:03d}.pac"
        assert not os.path.exists(f"{arcade}/chr/c{c:02d}/d{d:03d}"), "arcade already has " + dst
        assert not os.path.exists(f"{arcade}/ui/member_card/{d:03d}"), "arcade already has card art " + str(d)
        os.makedirs(os.path.dirname(dst), exist_ok=True)
        data, st = convert(open(f"{ps4}/chr/{src}", "rb").read())
        assert len(data) < 1 << 24, f"{src}: {len(data)} bytes, over the 16 MiB costume limit"
        open(dst, "wb").write(data)
        tmpl = open(f"{arcade}/ui/member_card/{t:03d}/mbc{c}{t:03d}.pac", "rb").read()
        pm = open(f"{ps4}/ui/member_card/{art:03d}/mbc{c}{art:03d}.pac", "rb").read() if art else None
        mdst = f"{out}/ui/member_card/{d:03d}/mbc{c}{d:03d}.pac"
        os.makedirs(os.path.dirname(mdst), exist_ok=True)
        open(mdst, "wb").write(mbc(tmpl, pm, f"{c}{t:03d}", f"{c}{d:03d}"))
        print(src, "->", dst, len(data), st.get("unified_bytes_cut"))


if __name__ == "__main__":
    main()
