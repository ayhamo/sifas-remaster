"""PS4 (CUSA24620) costume .pac -> SIFAC arcade layout.

Same ll3 engine, same BMAR104 models, same linear BC7 btx textures. Two changes are made:
  * btx version 0x102 -> 0x101 (arcade uses 0x101 in all 6,033 textures checked);
  * the PS4-only "unified_mesh" meshes are made invisible (see bmar() below).
Refuses files with cmp-wrapped entries (not seen in costume pacs) instead of guessing.

usage: python ps4cos.py convert SRC.pac DST.pac
       python ps4cos.py inventory PS4_CHR_DIR ARCADE_CHR_DIR
"""
import os, struct, sys


def arc(b, base=0):
    assert b[base:base + 4] == b"ARC\0", b[base:base + 4]
    n = struct.unpack_from("<H", b, base + 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, base + 0x30)
    for o in offs:
        s = base + o
        size, hl = struct.unpack_from("<IH", b, s)
        yield s + hl, size


def convert(b):
    b = bytearray(b); stats = {"btx": 0, "patched": 0}

    def walk(base):
        for p, size in arc(b, base):
            head = bytes(b[p:p + 4])
            if head == b"ARC\0":
                walk(p)
            elif head == b"cmp\0":
                raise SystemExit("cmp-wrapped entry at 0x%x: not handled" % p)
            elif head == b"BMAR":
                bmar(p)
            elif head == b"btx\0":
                stats["btx"] += 1
                ver = struct.unpack_from("<I", b, p + 4)[0]
                if ver == 0x102:
                    struct.pack_into("<I", b, p + 4, 0x101); stats["patched"] += 1
                elif ver != 0x101:
                    raise SystemExit("btx version 0x%x at 0x%x" % (ver, p))
    def bmar(p):
        # Every PS4 model has 1-2 extra meshes named "unified_mesh" (the whole outfit merged into one, material
        # "UnifiedMeshMat" without a texture); no arcade model has them, and the arcade engine draws them as big
        # untextured sheets. They are neutralised in place: all their triangle indices are set to 0, so every triangle
        # is degenerate and draws nothing (no size or pointer changes). Everything else in the model is left as is: the
        # per-mesh palette (count record +0x10) and MESH +0x5E use the same values arcade models use.
        assert bytes(b[p:p + 8]) == b"BMAR104\0"
        for s, size in arc(b, p + 8):
            if bytes(b[s:s + 4]) != b"BML\0":          # parts are named after the model; the BML part starts with its BML chunk
                continue
            q = s
            while q + 12 <= s + size:
                tag = bytes(b[q:q + 4]); sz = struct.unpack_from("<I", b, q + 4)[0]
                if tag == b"\0\0\0\0":
                    break
                body = q + 12
                if tag == b"BML\0" and struct.unpack_from("<H", b, body + 14)[0] != 0:
                    # BML header +14: 1 in every PS4 model (they all have unified meshes), 0 in all 528 arcade models.
                    struct.pack_into("<H", b, body + 14, 0); stats["unified_flag_cleared"] = 1
                if tag == b"NODE":
                    # NODE layout differs: PS4 +0x60 s32 parent index, +0x64 flags; arcade +0x60 flags, +0x64 0 (the
                    # arcade finds parents by the name pointer at +0x08). Verified on c11/d132, which exists in both
                    # builds: PS4 +0x64 == arcade +0x60 for 439/439 nodes. Without this the arcade reads the parent
                    # index as flags (root: 0xFFFFFFFF) and bones break.
                    flags = struct.unpack_from("<I", b, body + 0x64)[0]
                    struct.pack_into("<II", b, body + 0x60, flags, 0)
                    stats["nodes"] = stats.get("nodes", 0) + 1
                if tag == b"MESH":
                    name_at, ib_at = struct.unpack_from("<Q8xQ", b, body)
                    name = bytes(b[s + name_at:b.index(b"\0", s + name_at)])
                    if name == b"unified_mesh":
                        nidx = struct.unpack_from("<I", b, body + 0x50)[0]
                        b[s + ib_at:s + ib_at + 2 * nidx] = bytes(2 * nidx)
                        stats["unified_hidden"] = stats.get("unified_hidden", 0) + 1
                q = (q + 12 + sz + 3) & ~3

    walk(0)
    return shrink(bytes(b), stats), stats


def arc_rebuild(b, replace, align):
    """Re-lay an ARC (b = the ARC bytes) with some entry payloads replaced; header/records kept, padding to align."""
    n = struct.unpack_from("<H", b, 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, 0x30)
    out = bytearray(b[:offs[0]]); new = []
    for i, o in enumerate(offs):
        size, hl = struct.unpack_from("<IH", b, o)
        end = offs[i + 1] if i + 1 < n else len(b)
        data = replace.get(i, b[o + hl:o + hl + size])
        new.append(len(out))
        head = bytearray(b[o:o + hl]); struct.pack_into("<I", head, 0, len(data))
        out += head + data
        if i + 1 < n:
            out += bytes((-len(out)) % align)
        else:
            out += bytes(end - (o + hl + size)) if i not in replace else bytes((-len(out)) % align)
    struct.pack_into("<%dI" % n, out, 0x30, *new)
    return bytes(out)


def shrink_bml(P, stats):
    """Physically drop the unified_mesh vertex/index data (2.8-3.6 MB per costume).

    The arcade loads a costume .pac into a 16 MiB buffer: every arcade costume is < 16,777,216 bytes (largest
    16,182,272), and in the 9-member test only the converted files under that size loaded (c13 d160, c21/c22 d260);
    the eight larger ones fell back to the default outfit. Each unified_mesh keeps its MESH chunk but its vertex DATA
    chunk is cut to one vertex and its index DATA chunk to one degenerate triangle (3 zero indices); vertex/index counts
    in MESH (+0x50/+0x54) and in its count record (u64 nvtx, u64 nidx) are set to 1/3. Cuts are multiples of 64 bytes,
    so every later offset keeps its alignment; every pointer (POF0 list) and POF0 position is relocated."""
    ch = []; pos = 0
    while pos + 12 <= len(P):
        tag = P[pos:pos + 4]; size = struct.unpack_from("<I", P, pos + 4)[0]
        ch.append([pos, tag, size])
        if tag == b"\0\0\0\0":
            break
        pos = (pos + 12 + size + 3) & ~3
    owner = {c[0] + 12: c for c in ch if c[1] == b"DATA"}
    pof = [c for c in ch if c[1] == b"POF0"]; assert len(pof) == 1
    pcount = struct.unpack_from("<I", P, pof[0][0] + 12)[0]
    ents = list(struct.unpack_from("<%dI" % (pof[0][2] // 4 - 1), P, pof[0][0] + 16))
    assert pcount == len(ents) + 1
    P = bytearray(P); cuts = []
    for c in ch:
        if c[1] != b"MESH":
            continue
        body = c[0] + 12
        name_at, vb, ib, cr = struct.unpack_from("<4Q", P, body)
        if bytes(P[name_at:P.index(b"\0", name_at)]) != b"unified_mesh":
            continue
        nidx, nvtx = struct.unpack_from("<II", P, body + 0x50); stride = struct.unpack_from("<H", P, body + 0x5A)[0]
        assert struct.unpack_from("<QQ", P, cr) == (nvtx, nidx), "count record not as expected"
        for at, need, full in ((vb, stride, nvtx * stride), (ib, 6, nidx * 2)):
            d = owner[at]; assert d[2] >= full
            assert sum(1 for e in ents if struct.unpack_from("<Q", P, e)[0] in range(at, at + d[2])) == 1, "shared buffer"
            cut = (d[2] - need) // 64 * 64
            if cut:
                cuts.append((at + d[2] - cut, cut)); d[2] -= cut
                struct.pack_into("<I", P, d[0] + 4, d[2])
        P[ib:ib + 6] = bytes(6)
        struct.pack_into("<II", P, body + 0x50, 3, 1)
        struct.pack_into("<QQ", P, cr, 1, 3)
    if not cuts:
        return bytes(P)
    cuts.sort()

    def reloc(x):
        s = 0
        for start, ln in cuts:
            assert not (start <= x < start + ln) or x == start + ln, "pointer into removed data"
            if x >= start + ln:
                s += ln
        return x - s
    vals = [struct.unpack_from("<Q", P, e)[0] for e in ents]
    out = bytearray(); last = 0
    for start, ln in cuts:
        out += P[last:start]; last = start + ln
    out += P[last:]
    new_ents = [reloc(e) for e in ents]
    for e, v in zip(new_ents, vals):
        struct.pack_into("<Q", out, e, reloc(v))
    struct.pack_into("<%dI" % len(new_ents), out, reloc(pof[0][0]) + 16, *new_ents)
    stats["unified_bytes_cut"] = sum(ln for _, ln in cuts)
    return bytes(out)


def shrink(b, stats):
    """Rebuild the pac with smaller BML parts (see shrink_bml); outer ARC entries align to 0x80, BMAR parts to 0x10."""
    n = struct.unpack_from("<H", b, 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, 0x30)
    assert arc_rebuild(b, {}, 0x80) == b, "outer ARC layout not reproducible"
    rep = {}
    for i, o in enumerate(offs):
        size, hl = struct.unpack_from("<IH", b, o)
        m = b[o + hl:o + hl + size]
        if m[:8] != b"BMAR104\0":
            continue
        inner = m[8:]
        assert arc_rebuild(inner, {}, 0x10) == inner, "BMAR ARC layout not reproducible"
        k = struct.unpack_from("<H", inner, 6)[0]; ioffs = struct.unpack_from("<%dI" % k, inner, 0x30); irep = {}
        for j, io in enumerate(ioffs):
            isz, ihl = struct.unpack_from("<IH", inner, io)
            part = inner[io + ihl:io + ihl + isz]
            if part[:4] == b"BML\0":
                irep[j] = shrink_bml(part, stats)
        rep[i] = m[:8] + arc_rebuild(inner, irep, 0x10)
    return arc_rebuild(b, rep, 0x80)


def arc_names(b, base):
    n = struct.unpack_from("<H", b, base + 6)[0]
    r = base + (0x30 + 4 * n + 31) // 32 * 32
    first = base + struct.unpack_from("<I", b, base + 0x30)[0]
    for k in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        yield bytes(b[r + 0x14:r + 0x14 + nl - 1]).decode("latin-1")
        r += 0x14 + nl
        while k + 1 < n and r < first and b[r] == 0:
            r += 1


def inventory(ps4, arcade):
    extra = []
    for c in sorted(os.listdir(ps4)):
        cd = os.path.join(ps4, c)
        if not os.path.isdir(cd):
            continue
        for d in sorted(os.listdir(cd)):
            dd = os.path.join(cd, d)
            if not os.path.isdir(dd):
                continue
            for f in sorted(os.listdir(dd)):
                if f.endswith(".pac") and not os.path.exists(os.path.join(arcade, c, d, f)):
                    extra.append(f"{c}/{d}/{f}")
    for e in extra:
        print(e)
    print(len(extra), "PS4-only costume files", file=sys.stderr)


if __name__ == "__main__":
    if sys.argv[1] == "convert":
        out, st = convert(open(sys.argv[2], "rb").read())
        tmp = sys.argv[3] + ".tmp"
        open(tmp, "wb").write(out); os.replace(tmp, sys.argv[3])
        print(sys.argv[2], "->", sys.argv[3], st)
    elif sys.argv[1] == "inventory":
        inventory(sys.argv[2], sys.argv[3])
