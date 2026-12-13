"""Add (or replace) a stage row in live_common.pac -> camera_env_datas.bin -> s_camera_stage_env_datas.

Row (0x50 bytes): u32 stage id, u32 element count (>= 1), u64 pointer (file offset, POF0-fixed) to elements, 0x40 zero.
Element (8 bytes): u32 flare id (the id of the camera-timeline type-100 record), u8 R, G, B, A.
The new table (old rows + new row) and the new elements go in a new DATA chunk before POF0 (old data left in place),
the SYM is repointed/resized and POF0 gets an entry for every new row's pointer (same scheme as stage_port/add_stage.py).

usage: python flare_row.py IN_live_common.pac OUT_live_common.pac STAGE  SPEC
  SPEC = copy:N          -> point the new row at stage N's existing element list (no new element bytes)
       | 0:RRGGBBAA,1:RRGGBBAA,...  -> new element list
"""
import os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "costume_port"))
from add_cards import find, blbn_syms, arc_rebuild
W = 0x50


def add_row(m, stage, spec):
    m = bytearray(m)
    sp, off, size = blbn_syms(m)["s_camera_stage_env_datas"]
    rows = [bytes(m[off + W * k:off + W * k + W]) for k in range(size // W)]
    ids = [struct.unpack_from("<I", r)[0] for r in rows]
    rows = [r for r, i in zip(rows, ids) if i != stage]          # replace if already there
    pof = m.rfind(b"POF0")
    psz, pfl, count = struct.unpack_from("<III", m, pof + 4)
    entries = list(struct.unpack_from("<%dI" % (psz // 4 - 1), m, pof + 16))
    tail = m[pof + 12 + psz:]
    es = set(entries)
    for k in range(size // W):
        assert off + W * k + 8 in es, "POF0 layout not as expected"
    base = (pof + 12 + 7) // 8 * 8; gap = base - (pof + 12)
    pad = (-base) % 16; arr = base + pad
    n = len(rows) + 1
    if spec.startswith("copy:"):
        src = rows[[struct.unpack_from("<I", r)[0] for r in rows].index(int(spec[5:]))]
        cnt, ptr = struct.unpack_from("<IQ", src, 4); elems = b""
    else:
        el = [(int(a), bytes.fromhex(c)) for a, c in (x.split(":") for x in spec.split(","))]
        elems = b"".join(struct.pack("<I", a) + c for a, c in el); cnt = len(el); ptr = arr + W * n
    assert cnt >= 1, "count 0 makes the game read element 0 anyway"
    row = struct.pack("<IIQ", stage, cnt, ptr) + bytes(W - 16)
    body = bytes(pad) + b"".join(rows) + row + elems
    body += bytes((-len(body)) % 8)
    chunk = b"DATA" + struct.pack("<II", len(body), 0x80000) + bytes(gap) + body
    new_entries = entries + [arr + W * k + 8 for k in range(n)]
    pofb = struct.pack("<I", count + n) + struct.pack("<%dI" % len(new_entries), *new_entries)
    out = bytearray(m[:pof] + chunk + b"POF0" + struct.pack("<II", len(pofb), pfl) + pofb + tail)
    struct.pack_into("<Q", out, sp + 12, arr)
    struct.pack_into("<I", out, sp + 32, W * n)
    return bytes(out)


def lookup(m, stage, fid):
    """What FUN_1401430f0 (type 100) does: colour for (stage, flare id)."""
    _, off, size = blbn_syms(m)["s_camera_stage_env_datas"]
    for k in range(size // W):
        sid, cnt, ptr = struct.unpack_from("<IIQ", m, off + W * k)
        if sid == stage:
            for j in range(cnt):
                if struct.unpack_from("<I", m, ptr + 8 * j)[0] == fid:
                    return m[ptr + 8 * j + 4:ptr + 8 * j + 8].hex()
            return m[ptr + 4:ptr + 8].hex()                # id not listed -> element 0's colour
    return "ffffffff"                                      # stage not listed -> white


def main():
    src, dst, stage, spec = sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4]
    d = open(src, "rb").read()
    assert d[:4] == b"ARC\0" and arc_rebuild(d, {}) == d, "ARC layout not reproducible"
    i, m = find(d, "camera_env_datas.bin")
    assert m[:4] == b"BLBN"
    m2 = add_row(m, stage, spec)
    d2 = arc_rebuild(d, {i: m2})
    # read back
    _, m3 = find(d2, "camera_env_datas.bin")
    assert m3 == m2
    s_old = blbn_syms(m); s_new = blbn_syms(m3)
    for k, v in s_old.items():
        if k != "s_camera_stage_env_datas":
            assert m[v[1]:v[1] + v[2]] == m3[s_new[k][1]:s_new[k][1] + s_new[k][2]], k
    print("rows", s_new["s_camera_stage_env_datas"][2] // W, "| file", len(m), "->", len(m3))
    for st in (stage, 1, 10, 91 if stage != 91 else 92):
        print(" stage %d: id0 %s id1 %s id2 %s" % (st, lookup(m3, st, 0), lookup(m3, st, 1), lookup(m3, st, 2)))
    tmp = dst + ".tmp"; open(tmp, "wb").write(d2); os.replace(tmp, dst)
    print("wrote", dst, len(d2))


if __name__ == "__main__":
    main()
