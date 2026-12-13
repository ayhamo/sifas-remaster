"""Add a stage row to the arcade stage table (common/common.pac -> stage_common.pac/stage_datas.bin, s_stage_datas).

Rows are 56 bytes: u32 id, u32 file id (stage/stNNN.pac; 311 -> st111), u64 title*, u64 phonetic*, u32 kind
(0 μ's, 1 Aqours, 2 Saint Snow), u32 light value, f32, u32, u32, f32, u64 flags. Pointers are fixed up through POF0
(entry = absolute field position), as in the card table (see costume_port/add_cards.py).
The new row copies the template row (st018) and gets its own id, file id and name strings.

usage: python add_stage.py IN_common.pac OUT_common.pac [BASE_common.pac] [ID:KIND:TITLE:PHONETIC ...]
  BASE (e.g. common.pac.arcade): take the untouched stage table from there, so a re-run replaces the added rows
  instead of failing on "already in the table". Rows (file id = id, template row st018, kind 0 mu's / 1 Aqours /
  2 Saint Snow); none given = the stage-91 Snow halation row. Pass every SIFAS stage in one run (each run starts from BASE).
"""
import os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "costume_port"))
from add_cards import unpack_cmp, pack_cmp, arc_rebuild, find, blbn_syms

NEW_ID, FILE_ID, TEMPLATE_ID = 91, 91, 18
TITLE, PHONETIC = "Snow halation", "すのーはれーしょん"
W = 56


ROWS = [(NEW_ID, 0, TITLE, PHONETIC)]


def add_row(m, NEW_ID=NEW_ID, KIND=0, TITLE=TITLE, PHONETIC=PHONETIC):
    FILE_ID = NEW_ID
    m = bytearray(m)
    sp, off, size = blbn_syms(m)["s_stage_datas"]
    rows = [m[off + W * k:off + W * k + W] for k in range(size // W)]
    ids = [struct.unpack_from("<I", r)[0] for r in rows]
    assert NEW_ID not in ids, "stage %d already in the table" % NEW_ID
    tmpl = rows[ids.index(TEMPLATE_ID)]
    pof = m.rfind(b"POF0")
    psz = struct.unpack_from("<I", m, pof + 4)[0]
    count = struct.unpack_from("<I", m, pof + 12)[0]
    entries = list(struct.unpack_from("<%dI" % (psz // 4 - 1), m, pof + 16))
    tail = m[pof + 12 + psz:]
    es = set(entries)
    for k in range(len(rows)):
        assert off + W * k + 8 in es and off + W * k + 16 in es, "POF0 layout not as expected"
    # The game's chunk walker (ll3 rva 0x3352e0) puts a chunk's body at the next multiple of the alignment in the
    # header's u16 at +0xA (8 for flags 0x80000) after the 12-byte header; the bytes in between are not part of the
    # chunk size. So: header, gap to 8, then the body (16-alignment padding inside the body is counted in its size).
    base = (pof + 12 + 7) // 8 * 8; gap = base - (pof + 12)
    pad = (-base) % 16; arr = base + pad
    n = len(rows) + 1
    strings = bytearray(); at = {}
    for t in (TITLE, PHONETIC):
        at[t] = arr + W * n + len(strings)
        strings += t.encode() + b"\0"; strings += bytes((-len(strings)) % 8)
    row = bytearray(tmpl)
    struct.pack_into("<II", row, 0, NEW_ID, FILE_ID)
    struct.pack_into("<QQ", row, 8, at[TITLE], at[PHONETIC])
    struct.pack_into("<I", row, 24, KIND)
    body = bytes(pad) + b"".join(rows) + row + strings
    body += bytes((-len(body)) % 8)
    chunk = b"DATA" + struct.pack("<II", len(body), 0x80000) + bytes(gap) + body
    new_entries = entries + [arr + W * k + f for k in range(n) for f in (8, 16)]
    pofb = struct.pack("<I", count + 2 * n) + struct.pack("<%dI" % len(new_entries), *new_entries)
    out = bytearray(m[:pof] + chunk + b"POF0" + struct.pack("<II", len(pofb), 0x40000) + pofb + tail)
    struct.pack_into("<Q", out, sp + 12, arr)
    struct.pack_into("<I", out, sp + 32, W * n)
    return bytes(out)


def main():
    src, dst = sys.argv[1:3]
    d = unpack_cmp(open(src, "rb").read())
    si, sc = find(d, "stage_common.pac")
    rows = [(int(a.split(":")[0]), int(a.split(":")[1]), *a.split(":", 3)[2:]) for a in sys.argv[4:]] or ROWS
    if len(sys.argv) > 3:
        _, sc = find(unpack_cmp(open(sys.argv[3], "rb").read()), "stage_common.pac")
    packed = sc[:8] == b"cmp\0lzma"
    inner = unpack_cmp(sc) if packed else sc
    assert arc_rebuild(d, {}) == d and arc_rebuild(inner, {}) == inner, "ARC layout not reproducible"
    mi, m = find(inner, "stage_datas.bin")
    m2 = m
    for rid, kind, title, phon in rows:
        m2 = add_row(m2, rid, kind, title, phon)
    inner2 = arc_rebuild(inner, {mi: m2})
    d2 = arc_rebuild(d, {si: pack_cmp(inner2) if packed else inner2})
    out = pack_cmp(d2)
    # read back
    _, sc3 = find(unpack_cmp(out), "stage_common.pac"); sc3 = unpack_cmp(sc3) if packed else sc3
    _, m3 = find(sc3, "stage_datas.bin"); _, o3, s3 = blbn_syms(m3)["s_stage_datas"]
    last = m3[o3 + s3 - W:o3 + s3]; tp = struct.unpack_from("<Q", last, 8)[0]
    print("rows", s3 // W, "last", struct.unpack_from("<II", last), m3[tp:m3.index(b"\0", tp)].decode(), "| stage_common packed:", packed)
    tmp = dst + ".tmp"; open(tmp, "wb").write(out); os.replace(tmp, dst)
    print("wrote", dst, len(out))


if __name__ == "__main__":
    main()
