"""Add PS4-only costume cards to the SIFAC arcade card table (common/common.pac -> card.pac/member_card_datas.bin).

The arcade table s_member_card_datas is 64-byte rows (id, number, variant, dress cc*1000+ddd, char, series,
u64 name / phonetic / explanation string offsets, c, d, e, 0). BLBN pointers are file offsets fixed up through the
POF0 list (entry = absolute field position). This script:
  * copies the old rows plus the new ones into a new DATA chunk placed before POF0 (old chunk left in place, unused),
  * writes the new name strings there, points the SYM at the new array, adds POF0 entries for the new pointer fields,
  * rebuilds card.pac and common.pac and lzma-compresses it like the original (lc3 lp0 pb2, 64 KiB dictionary).
Self-check first: rebuilding with no change must reproduce the original bytes.

usage: python add_cards.py ARCADE_common.pac PS4_common.pac OUT_common.pac
"""
import lzma, struct, sys

# (series, Japanese name, phonetic, template series in the arcade table for c/d/e/explanation)
NEW = {160: ("マリンペイントメモリーズ", "まりんぺいんとめもりーず", 132),
       260: ("スノーペイントメモリーズ", "すのーぺいんとめもりーず", 217)}

# Series with no PS4 card rows (stage_rest.py): rows are made from the arcade rows of a template series of the same
# character (both variants), with id = char*10000 + series*10 + (template id % 10), dress = char*1000 + series.
# value: (template series, name, phonetic); None = template name + "（スペシャルカラー）" (PS4 wording, mission text).
SPECIAL = "（スペシャルカラー）"
EXTRA = {b + 300: (b, None, None) for b in (3, 9, 23, 27, 50, 105, 107, 109, 114, 115, 132)}
EXTRA.update({d: (110, f"{n} Live Tシャツ", None) for d, n in ((151, "1st"), (152, "2nd"), (153, "3rd"), (155, "5th"), (156, "6th"))})
EXTRA[360] = (56, "サクラペイントメモリーズ", "さくらぺいんとめもりーず")
EXTRA_CHARS = {360: range(1, 10)}


def unpack_cmp(b):
    assert b[:8] == b"cmp\0lzma", b[:8]
    us = struct.unpack_from("<I", b, 12)[0]; s = b[16:]
    return lzma.decompress(s[:5] + struct.pack("<Q", us) + s[5:], format=lzma.FORMAT_ALONE)


def pack_cmp(d):
    f = [{"id": lzma.FILTER_LZMA1, "dict_size": 1 << 16, "lc": 3, "lp": 0, "pb": 2}]
    z = lzma.compress(d, format=lzma.FORMAT_ALONE, filters=f)
    body = z[:5] + z[13:]                      # drop the 8-byte size field, as the game's files do
    return b"cmp\0lzma" + struct.pack("<II", len(body), len(d)) + body


def arc_entries(b):
    assert b[:4] == b"ARC\0"
    n = struct.unpack_from("<H", b, 6)[0]
    offs = list(struct.unpack_from("<%dI" % n, b, 0x30))
    ents = []
    for i, o in enumerate(offs):
        size, hl = struct.unpack_from("<IH", b, o)
        nxt = offs[i + 1] if i + 1 < n else len(b)
        ents.append({"off": o, "hl": hl, "head": b[o:o + hl], "data": b[o + hl:o + hl + size], "gap": nxt - (o + hl + size)})
    return n, offs, ents


def arc_name(b, i):
    """name of entry i (records after the offset table)."""
    n = struct.unpack_from("<H", b, 6)[0]
    r = (0x30 + 4 * n + 31) // 32 * 32
    for k in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        if k == i:
            return b[r + 0x14:r + 0x14 + nl - 1].decode("latin-1")
        r += 0x14 + nl
        while r < len(b) and b[r] == 0 and k + 1 < n:
            r += 1


def arc_rebuild(b, replace):
    """replace: {index: new payload}. Keeps the table/records bytes, re-lays entries with the original alignment."""
    n, offs, ents = arc_entries(b)
    align = 0x80
    out = bytearray(b[:offs[0]])
    new_offs = []
    for i, e in enumerate(ents):
        data = replace.get(i, e["data"])
        new_offs.append(len(out))
        head = bytearray(e["head"]); struct.pack_into("<I", head, 0, len(data))
        out += head + data
        if i + 1 < n:
            out += b"\0" * ((-len(out)) % align)
        else:
            out += b"\0" * (e["gap"] if i not in replace else (-len(out)) % align)
    struct.pack_into("<%dI" % n, out, 0x30, *new_offs)
    return bytes(out)


def find(b, name):
    n = struct.unpack_from("<H", b, 6)[0]
    for i in range(n):
        if arc_name(b, i) == name:
            return i, arc_entries(b)[2][i]["data"]
    raise SystemExit("missing " + name)


def blbn_syms(m):
    p, r = 12, {}
    while m[p:p + 4] == b"SYM\0":
        do, no, h, ds = struct.unpack_from("<QQII", m, p + 12)
        r[m[no:m.index(b"\0", no)].decode()] = (p, do, ds)
        p += 12 + struct.unpack_from("<I", m, p + 4)[0]
    return r


def add_rows(m, rows_new):
    """m: member_card_datas.bin; rows_new: list of (64-byte row without string ptrs filled, name, phonetic)."""
    m = bytearray(m)
    sy = blbn_syms(m)
    sp, old_off, old_size = sy["s_member_card_datas"]
    pof = m.rfind(b"POF0\0")
    pof = m.rfind(b"POF0", 0, len(m))
    assert m[pof:pof + 4] == b"POF0"
    psz = struct.unpack_from("<I", m, pof + 4)[0]
    pof_body = m[pof + 12:pof + 12 + psz]
    tail = m[pof + 12 + psz:]                          # terminator chunk
    count = struct.unpack_from("<I", pof_body, 0)[0]
    entries = list(struct.unpack_from("<%dI" % (psz // 4 - 1), pof_body, 4))
    eset = set(entries)
    for k in range(old_size // 64):                    # sanity: the old rows' string fields are in POF0
        for f in (0x18, 0x20, 0x28):
            assert old_off + 64 * k + f in eset, "POF0 layout not as expected"

    rows = bytearray(m[old_off:old_off + old_size])
    base = pof + 12                                    # new DATA chunk body (header goes at pof)
    # the game puts an 0x80000 chunk's body at the next multiple of 8 after its header (see stage_port/add_stage.py);
    # the card table's POF0 sits where that is already the case, so body = header end
    assert base % 8 == 0, "DATA body would not start where the game expects it"
    pad = (-base) % 16
    arr_off = base + pad
    nrows = old_size // 64 + len(rows_new)
    strings = bytearray(); str_at = {}
    str_base = arr_off + 64 * nrows

    def s(text):
        if text not in str_at:
            str_at[text] = str_base + len(strings)
            strings.extend(text.encode("utf-8") + b"\0")
            strings.extend(b"\0" * ((-len(strings)) % 8))
        return str_at[text]
    for row, name, phon in rows_new:
        row = bytearray(row)
        struct.pack_into("<QQ", row, 0x18, s(name), s(phon))
        rows += row
    body = b"\0" * pad + rows + strings
    body += b"\0" * ((-len(body)) % 8)
    chunk = b"DATA" + struct.pack("<II", len(body), 0x80000) + body
    new_entries = [arr_off + 64 * k + f for k in range(nrows) for f in (0x18, 0x20, 0x28)]
    pof_new = struct.pack("<I", count + len(new_entries)) + struct.pack("<%dI" % (len(entries) + len(new_entries)), *(entries + new_entries))
    out = m[:pof] + chunk + b"POF0" + struct.pack("<II", len(pof_new), 0x40000) + pof_new + tail
    out = bytearray(out)
    struct.pack_into("<Q", out, sp + 12, arr_off)          # SYM: tag, u32 0x18, u32 flags, then u64 data, u64 name, u32 hash, u32 size
    struct.pack_into("<I", out, sp + 32, 64 * nrows)
    return bytes(out)


def main():
    arc_pac, ps4_pac, out_path = sys.argv[1:4]
    raw = open(arc_pac, "rb").read()
    d = unpack_cmp(raw)
    assert arc_rebuild(d, {}) == d, "ARC rebuild self-check failed (top)"
    ci, card = find(d, "card.pac")
    assert arc_rebuild(card, {}) == card, "ARC rebuild self-check failed (card.pac)"
    mi, m = find(card, "member_card_datas.bin")
    sy = blbn_syms(m); _, off, size = sy["s_member_card_datas"]
    arcade_rows = [m[off + 64 * k:off + 64 * k + 64] for k in range(size // 64)]
    ids = {struct.unpack_from("<I", r)[0] for r in arcade_rows}
    numbers = {struct.unpack_from("<I", r, 4)[0] for r in arcade_rows}
    by_key = {(struct.unpack_from("<I", r, 0x10)[0], struct.unpack_from("<I", r, 0x14)[0], struct.unpack_from("<I", r, 8)[0]): r for r in arcade_rows}

    p = unpack_cmp(open(ps4_pac, "rb").read())
    _, pcard = find(p, "card.pac"); _, pm = find(pcard, "member_card_datas.bin")
    _, poff, psize = blbn_syms(pm)["s_member_card_datas"]
    new = []
    next_number = max(numbers) + 1
    for k in range(psize // 28):
        cid, num, var, dress, ch, ser, z = struct.unpack_from("<7I", pm, poff + 28 * k)
        if ser not in NEW or cid in ids:
            continue
        name, phon, tser = NEW[ser]
        tmpl = by_key[(ch, tser, var)]
        if num in numbers:
            num, next_number = next_number, next_number + 1
        row = bytearray(tmpl)
        struct.pack_into("<6I", row, 0, cid, num, var, dress, ch, ser)
        new.append((bytes(row), name, phon))
        print("add card", cid, "number", num, "variant", var, "chr/c%02d/d%03d" % (ch, dress % 1000), name)

    def text(r, f):
        p = struct.unpack_from("<Q", r, f)[0]
        return m[p:m.index(b"\0", p)].decode()
    used_series = {struct.unpack_from("<I", r, 0x14)[0] for r in arcade_rows}
    for ser, (tser, name, phon) in sorted(EXTRA.items()):
        assert ser not in used_series and ser not in NEW, ser
        for r in arcade_rows:
            cid, num, var, dress, ch, s0 = struct.unpack_from("<6I", r, 0)
            if s0 != tser or (ser in EXTRA_CHARS and ch not in EXTRA_CHARS[ser]):
                continue
            nid = ch * 10000 + ser * 10 + cid % 10
            assert nid not in ids
            row = bytearray(r)
            struct.pack_into("<6I", row, 0, nid, next_number, var, ch * 1000 + ser, ch, ser)
            next_number += 1
            if name is None:
                nm, ph = text(r, 0x18) + SPECIAL, text(r, 0x20) + "すぺしゃるからー"
            else:
                nm, ph = name, phon or text(r, 0x20)
            new.append((bytes(row), nm, ph))
            print("add card", nid, "variant", var, "chr/c%02d/d%03d" % (ch, ser), nm)
    m2 = add_rows(m, new)
    card2 = arc_rebuild(card, {mi: m2})
    d2 = arc_rebuild(d, {ci: card2})
    out = pack_cmp(d2)
    assert unpack_cmp(out) == d2
    # read back
    _, c3 = find(unpack_cmp(out), "card.pac"); _, m3 = find(c3, "member_card_datas.bin")
    _, o3, s3 = blbn_syms(m3)["s_member_card_datas"]
    last = m3[o3 + s3 - 64:o3 + s3]
    np_ = struct.unpack_from("<Q", last, 0x18)[0]
    print("rows", s3 // 64, "last", struct.unpack_from("<I", last)[0], m3[np_:m3.index(b"\0", np_)].decode())
    tmp = out_path + ".tmp"
    open(tmp, "wb").write(out)
    import os; os.replace(tmp, out_path)
    print("wrote", out_path, len(out), "bytes (original", len(raw), ")")


if __name__ == "__main__":
    main()
