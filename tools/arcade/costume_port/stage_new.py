"""Stage the PS4-only new costumes (d160 c11-c19, d260 c21-c22) in arcade layout.

Writes OUT/chr/cNN/dDDD/dDDD.pac (ps4cos conversion) and OUT/ui/member_card/DDD/mbcCCDDD.pac.
Card art: the arcade mbc has 4 layers (bg, chara, ef: 672x1100 BGRA8; lam: 672x1100 8-bit). The PS4 mbc has two
finished pictures (_00, _10) in the same BGRA8 format. The new arcade mbc takes a template arcade mbc of the same
character, renames it, puts the PS4 _00 picture in bg and empties the other layers (alpha 0 / 0).

usage: python stage_new.py PS4_ROOT ARCADE_ROOT OUT
"""
import os, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ps4cos import convert

NEW = {160: list(range(11, 20)), 260: [21, 22]}
TEMPLATE = {160: 132, 260: 217}


def name_hash(s):
    h = 0
    for c in s.encode():
        h = (h * 33 + c) & 0xFFFFFFFF
    return (h + (h >> 5)) & 0xFFFFFFFF


def arc_records(b):
    n = struct.unpack_from("<H", b, 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, 0x30)
    r = (0x30 + 4 * n + 31) // 32 * 32
    recs = []
    for k in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        recs.append((r, b[r + 0x14:r + 0x14 + nl - 1].decode(), offs[k]))
        r += 0x14 + nl
        while k + 1 < n and r < offs[0] and b[r] == 0:
            r += 1
    return recs


def entry(b, off):
    size, hl = struct.unpack_from("<IH", b, off)
    return off + hl, size


def build_mbc(tmpl, ps4, old, new):
    b = bytearray(tmpl)
    p = bytes(ps4)
    pic = None
    for r, nm, off in arc_records(p):
        if nm.endswith("_00"):
            s, size = entry(p, off); pic = p[s:s + size]
    assert pic is not None
    for r, nm, off in arc_records(bytes(b)):
        nn = nm.replace(old, new); assert len(nn) == len(nm)
        b[r + 0x14:r + 0x14 + len(nn)] = nn.encode()
        struct.pack_into("<I", b, r + 8, name_hash(nn))
        s, size = entry(b, off)
        no = struct.unpack_from("<I", b, s + 0x24)[0]
        b[s + no:s + no + len(nn)] = nn.encode()          # btx internal name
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
    for dress, chars in NEW.items():
        for c in chars:
            src = f"{ps4}/chr/c{c:02d}/d{dress:03d}/d{dress:03d}.pac"
            dst = f"{out}/chr/c{c:02d}/d{dress:03d}/d{dress:03d}.pac"
            assert not os.path.exists(f"{arcade}/chr/c{c:02d}/d{dress:03d}"), "arcade already has " + dst
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            data, st = convert(open(src, "rb").read())
            open(dst, "wb").write(data)
            t = TEMPLATE[dress]
            tmpl = open(f"{arcade}/ui/member_card/{t:03d}/mbc{c:02d}{t:03d}.pac", "rb").read()
            pm = open(f"{ps4}/ui/member_card/{dress:03d}/mbc{c:02d}{dress:03d}.pac", "rb").read()
            mdst = f"{out}/ui/member_card/{dress:03d}/mbc{c:02d}{dress:03d}.pac"
            os.makedirs(os.path.dirname(mdst), exist_ok=True)
            open(mdst, "wb").write(build_mbc(tmpl, pm, f"{c:02d}{t:03d}", f"{c:02d}{dress:03d}"))
            print(dst, st, "|", mdst)


if __name__ == "__main__":
    main()
