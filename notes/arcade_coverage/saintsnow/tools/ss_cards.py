"""Saint Snow (c21 Sarah, c22 Leah) rows of the arcade card tables, read from the archives themselves.
common/common.pac (installed, with the PS4 d160 / d260 rows added by costume_port/add_cards.py) and common.pac.arcade (the
dump's original). s_member_card_datas: 0x40-byte rows (+0 id = chara x 10000 + series x 10 + variant, +4 number, +8 variant,
+0xc dress = chara x 1000 + dNNN, +0x10 chara, +0x14 series, +0x18 char* dress name). Every other table in card.pac whose
rows carry a chara 21 / 22 is listed too (memorial cards: stride = table size / name count).
usage: ss_cards.py"""
import os, struct, sys, collections
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [os.path.join(HERE, "..", "..", "..", "..", "tools", "arcade", "batch"),
                os.path.join(HERE, "..", "..", "..", "arcade_test", "hd_chars", "scripts"),
                (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"),
                (__import__("os").environ["SIFAS_DEV"] + r"/tools/arcade/stage_port")]
import pac_syms  # noqa: E402
G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")


def cstr(p, o):
    return p[o:p.index(b"\0", o)].decode("utf-8", "replace")


for fn in ("common.pac.arcade", "common.pac"):
    print("=====", fn)
    raw = open(G + "/common/" + fn, "rb").read()
    if fn == "common.pac" and raw[:8] == b"cmp\0lzma":   # whole-file lzma (add_cards.py writes it with an end marker the streaming reader rejects)
        import lzma
        us = struct.unpack_from("<I", raw, 12)[0]; s5 = raw[16:]
        raw = lzma.decompress(s5[:5] + struct.pack("<q", -1) + s5[5:], format=lzma.FORMAT_ALONE)
    for tag, name, p in pac_syms.walk(raw):
        if not name.endswith(".bin") or p[:4] != b"BLBN":
            continue
        s = pac_syms.syms(p)
        if name.startswith("member_card_datas"):
            o, z = s["s_member_card_datas"]
            n = z // 0x40
            print(name, "rows", n)
            ser = collections.Counter()
            for r in range(n):
                b = o + 0x40 * r
                cid, num, var, dress, ch, se = struct.unpack_from("<6i", p, b)
                ser[(ch, dress)] += 1
                if ch in (21, 22):
                    nm = cstr(p, struct.unpack_from("<Q", p, b + 0x18)[0])
                    print("  card %d num %d var %d dress %d chara %d series %d  %s" % (cid, num, var, dress, ch, se, nm))
            dz = sorted({d for (c, d) in ser if c in (21, 22)})
            print("  Saint Snow dresses:", dz)
        elif name.startswith("memorial_card_datas"):
            names = {o2: cstr(p, o2) for k, (o2, z2) in s.items() if k.startswith("s_dress_name_")}
            o, z = s["s_memorial_card_datas"]
            n = len(names); st = z // n
            print(name, "rows", n, "stride", hex(st))
            for r in range(n):
                b = o + st * r
                v = struct.unpack_from("<%di" % (st // 4), p, b)
                hit = [k for k in range(0, st - 7, 8) if struct.unpack_from("<Q", p, b + k)[0] in names]
                nm = names[struct.unpack_from("<Q", p, b + hit[0])[0]] if hit else "?"
                if any(x in (21, 22) for x in v[:8]) or (v[0] // 10000) in (21, 22):
                    print("  ", v[:8], nm)
        else:
            # any other card table: report rows whose first ints mention 21 / 22 as a chara id
            for k, (o2, z2) in s.items():
                if k.startswith("s_") and z2 >= 0x40 and "name" not in k:
                    hits = [i for i in range(o2, o2 + z2 - 3, 4) if struct.unpack_from("<i", p, i)[0] in (21000 + 200, 22000 + 200, 21000 + 217, 22000 + 217, 21000 + 260, 22000 + 260)]
                    if hits:
                        print(name, k, "size", z2, "dress-id hits", len(hits))
