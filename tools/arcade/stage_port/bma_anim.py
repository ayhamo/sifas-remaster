"""Write arcade material animations (.bmarc, "BladeModelPac" ANMT tracks) for stage gimmicks.

Format (read from st006 motion.pac lightbox01.bmarc, see ANALYSIS.md):
  BMAR104\\0 + ARC(type "BladeModelPac", one part "<name>") whose part is a chunk list, every chunk 12-byte header
  (tag, u32 size, u32 0x00040000 = align 4), next chunk at (body + size + 3) & ~3, pointers are absolute part offsets
  listed in POF0 (u32 entries + 1, offsets):
    ANHD  "103\\0", f32 fps (60), f32 length in frames
    ANSK  same layout as ANMT, entries = model node names; pid 0 translation (3f), 3 rotation quaternion x y z w (4f),
          2 scale (3f). Kept from the template unless material_part gets nodes (then rewritten).
    ANMT  u64 -> material array, u16 materials, u16 tracks, u32 0
          material (24): u64 -> name, u64 -> tracks, u32 name_hash(name), u32 ntracks
          track (24):    u64 -> keys, u64 -> values, u32 nkeys, u32 pid
          key (12):      f32 frame, u32 byte offset into values, u32 0     (linear between keys)
  pids: 10 = glow colour RGB 0..1 (0.0196 = off), 9 = colour multiply RGB 0..255, 6 = alpha 0..255,
        4 / 5 = UV scroll (1 float). Stock files always carry the 5 tracks p10 p4 p5 p6 p9.
    ANVS  same layout as ANMT, but the entries name model nodes (looked up by name in the model's 0x100-byte node
          table) and carry one pid 11 track: value 0 clears the node's visible bit (+0x20 bit 2), anything else sets
          it (ll3 bl::gfx::mdl::VisibilityAnimator, rva 34f070 ctor / 34f3d0 apply; loaded by 2f2600 when the load
          flags have bit 4).
"""
import struct

DEFAULTS = {10: (0.0196, 0.0196, 0.0196), 4: (-0.0,), 5: (0.0,), 6: (255.0,), 9: (255.0, 255.0, 255.0)}
ORDER = (10, 4, 5, 6, 9)
FLAGS = 0x00040000
VIS_PID = 11


def name_hash(s):
    h = 0
    for c in s.encode():
        h = (h * 33 + c) & 0xFFFFFFFF
    return (h + (h >> 5)) & 0xFFFFFFFF


def _chunks(m):
    p = 0
    while True:
        tag = m[p:p + 4]; size = struct.unpack_from("<I", m, p + 4)[0]
        yield tag, p, size
        if tag == b"\0\0\0\0":
            return
        p = (p + 12 + size + 3) & ~3


def material_part(template, frames, materials, visibility=(), nodes=()):
    """template = part bytes of a stock bmarc (node section kept as is); materials = [(name, {pid: [(frame, value
    tuple)]})]; missing pids get their neutral default. visibility = [(node name, [(frame, (0.0 or 1.0,))])] adds an
    ANVS chunk. nodes = [(node name, {pid: keys})] (pid 0 translation 3f, 3 rotation quaternion xyzw 4f, 2 scale 3f)
    replaces the template's ANSK. Returns the new part bytes."""
    ch = {tag: (p, size) for tag, p, size in _chunks(template)}
    anmt = ch[b"ANMT"][0]; pof = ch[b"POF0"][0]
    cut = ch[b"ANSK"][0] if nodes else anmt                            # drop the template's node section
    n = struct.unpack_from("<I", template, pof + 4)[0] // 4 - 1          # entries (the count field is entries + 1)
    ptrs = [x for x in struct.unpack_from("<%dI" % n, template, pof + 16) if x < cut]
    out = bytearray(template[:cut])
    struct.pack_into("<f", out, 0x14, float(frames))
    mats = []
    for name, tracks in materials:
        t = dict((pid, [(0.0, DEFAULTS[pid])]) for pid in ORDER); t.update(tracks)
        # a pid given as None is left out (the material keeps its own value)
        mats.append((name, [(pid, t[pid]) for pid in ORDER if t[pid] is not None]
                     + [(p, v) for p, v in tracks.items() if p not in ORDER and v is not None]))
    groups = [(b"ANSK", [(name, sorted(tr.items())) for name, tr in nodes])] if nodes else []
    groups.append((b"ANMT", mats))
    if visibility:
        # ANVS: same layout as ANMT; entries = model node/mesh names, one pid 11 track (1 float: 0 hidden, else shown)
        groups.append((b"ANVS", [(name, [(VIS_PID, keys)]) for name, keys in visibility]))
    # the ANMT (and ANVS) chunk headers, then one DATA chunk with everything they point at
    body = cut
    heads = []
    for tag, ents in groups:
        heads.append(body + 12); body = (body + 12 + 16 + 3) & ~3
    data = body; dbody = data + 12
    d = bytearray(); fix = []

    def at(x): return dbody + x
    for (tag, ents), hb in zip(groups, heads):
        out += tag + struct.pack("<II", 16, FLAGS)
        out += struct.pack("<QHHI", at(len(d)), len(ents), sum(len(tr) for _, tr in ents), 0)
        out += bytes((-len(out)) % 4)
        ptrs.append(hb)
        marr = len(d); d += bytes(24 * len(ents))
        for mi, (name, tracks) in enumerate(ents):
            tarr = len(d); d += bytes(24 * len(tracks))
            for ti, (pid, keys) in enumerate(tracks):
                keys = sorted(keys)
                ko = len(d)
                vs = bytearray()
                for f, v in keys:
                    d += struct.pack("<fII", float(f), len(vs), 0)
                    vs += struct.pack("<%df" % len(v), *v)
                vo = len(d); d += vs
                struct.pack_into("<QQII", d, tarr + 24 * ti, at(ko), at(vo), len(keys), pid)
                fix += [tarr + 24 * ti, tarr + 24 * ti + 8]
            no = len(d); d += name.encode() + b"\0"; d += bytes((-len(d)) % 4)
            struct.pack_into("<QQII", d, marr + 24 * mi, at(no), at(tarr), name_hash(name), len(tracks))
            fix += [marr + 24 * mi, marr + 24 * mi + 8]
    out += bytes(data - len(out))
    out += b"DATA" + struct.pack("<II", len(d), FLAGS) + d
    out += bytes((-len(out)) % 4)
    ptrs += [at(x) for x in fix]
    out += b"POF0" + struct.pack("<II", 4 + 4 * len(ptrs), FLAGS) + struct.pack("<I%dI" % len(ptrs), len(ptrs) + 1, *ptrs)
    out += bytes((-len(out)) % 4)
    out += b"\0\0\0\0" + struct.pack("<II", 0, FLAGS)
    return bytes(out)


def rename_arc(arc, old, new):
    """Rename ARC records in place (same length): name bytes and name hash at record +8."""
    assert len(old) == len(new)
    b = bytearray(arc)
    n = struct.unpack_from("<H", b, 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, 0x30)
    r = (0x30 + 4 * n + 31) // 32 * 32
    for k in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        nm = b[r + 0x14:r + 0x14 + nl - 1].decode("latin1")
        if old in nm:
            nn = nm.replace(old, new)
            b[r + 0x14:r + 0x14 + nl - 1] = nn.encode()
            if struct.unpack_from("<I", b, r + 8)[0] == name_hash(nm):
                struct.pack_into("<I", b, r + 8, name_hash(nn))
        r += 0x14 + nl
        while k + 1 < n and r < offs[0] and b[r] == 0:
            r += 1
    return bytes(b)
