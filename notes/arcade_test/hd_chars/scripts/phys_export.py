"""Arcade outfit swing data -> phys.json next to each outfit's .arch (ARC_PHYSICS.md).

python -I phys_export.py <outfits dir> [folder ...]
  /g = the arcade game folder (read-only), /t = the SIF tools (pac_list). Folders c<member>_<series>; default all.
  Reads chr/cNN/<series>/<series>.pac -> dynamics -> dynamics_data_*.bin (BLBN, PHYSICS_FEASIBILITY.md 1) and writes
  {"units": [{name, type, inertia, decay, shape, gain, force, r0, r1, strands: [[bone, ...], ...]}, ...]}.
  Unit (s_dynamics_data list): +0x00 type, +0x08 name ptr, +0x10 strand array ptr, +0x18 strand count, +0x1c P block.
  P: +0x04 inertia, +0x08 decay, +0x0c shape, +0x10 gain, +0x14 force, +0x6c / +0x70 collision radii.
  Group (4, 9) / skirt (0x101): the array holds strands (272 bytes: +0x00 bone array ptr, +0x08 bone count). Chain (0) /
  double chain (8): the array holds the bones of one strand. Bone (264 bytes): +0x00 name ptr. Hit units (7) are skipped.
  Per-strand / per-bone overrides (-1 = inherit) and the angle limits are not exported (first version).
  Sleeve units (9) add "sleeve", skirt units (0x101) with a reference bone add "skirt2" (the root turn by the thighs).
"""
import sys, os, json, struct
sys.path.insert(0, "/t")
from pac_list import parse_arc, unpack_cmp


def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: b[o:o + s] for t, n, o, s, h in parse_arc(b)}


def syms(b):
    p = 0x0C; out = {}
    while b[p:p + 4] == b"SYM\0":
        sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4)
        out[b[noff:b.index(b"\0", noff)].decode()] = (doff, dsz); p += 12 + sz
    return out


BAD = []   # strands skipped in the current outfit (printed)


def units(b, key="s_dynamics_data", skip=()):
    """skip: record indices f5670 does not create (a base unit whose name is already loaded, see load())."""
    cs = lambda o: b[o:b.index(b"\0", o)].decode()
    S = syms(b); size = {o: s for o, s in S.values()}
    lo, cnt = struct.unpack_from("<QI", b, S[key][0])
    res = []
    for k in range(cnt):
        if k in skip: continue
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
        typ, = struct.unpack_from("<I", b, u)
        name = cs(struct.unpack_from("<Q", b, u + 8)[0])
        sp, sn = struct.unpack_from("<QI", b, u + 0x10)
        P = u + 0x1c
        inertia, decay, shape, gain, force = struct.unpack_from("<5f", b, P + 4)
        r0, r1 = struct.unpack_from("<2f", b, P + 0x6c)
        strands = []; bones = {}
        t24 = typ & 0xffffff   # f5670: the low 24 bits are the class, the top byte unit flags
        if t24 == 7: continue   # hit unit: strands that are colliders for other units, not simulated (not exported)
        if t24 in (0x201, 0x202): continue   # ManualHit (fcd50): a Sphere2 / Hoop collider (coll.json), no physics
        UP = prd(b, P)
        cl = None
        if t24 in (2, 3, 9, 0xc, 0x101):   # cloth-derived (f7d70 init, fa8.c 111-119): mode bytes; P+0x64 gets bit 29 when
            m11d, m11e, m11f, m120 = b[u + 0x11d], b[u + 0x11e], b[u + 0x11f], b[u + 0x120]   # +0x11e == 1, and +0x11d << 16
            m11c = b[u + 0x11c]
            if t24 == 3:   # Cuff: f42a0 builds the cloth record instead of reading these bytes (spec_b E): +0x11c = 1, +0x11d =
                # rec +0x11c, +0x11e = 0, +0x11f = 1, +0x120 = 0, levels 0xff (a ring); rec +0x11e != 0: +0x11c = 0 (open), +0x11f = 0
                opn = b[u + 0x11e] != 0   # open row, no roll
                m11c, m11d, m11e, m11f, m120 = (0 if opn else 1), b[u + 0x11c], 0, (0 if opn else 1), 0
            cl = dict(f35c0=m11f, f2e30_mode=m11e, b120=m120, b11d=m11d,
                      b11c=m11c,   # f7d70: unit record +0x11c != 0 -> the rows close into a ring, == 0 open (traced +0x338 / +0x340, physwork/round3/cape.md 1)
                      levels=[])           # per exported strand: unit record byte +0x121 + i (fa8.c 138-144 -> f3fa0 -> particle +0x2d4)
            UP["pm"] |= (0x20000000 if m11e == 1 else 0) | (m11d << 16)
        if t24 in (0, 5, 8, 10):   # chain (0, 5: f6fd0) / ChainAv2 (8: f77a0) / DblChain (10: f70b0, the same bone array at +0x10, count +0x18, 0x108-byte records, each particle P merged with the unit P +0x1c by ebdd0 / ebc70): the array is the bones themselves (264 bytes each), one strand
            strands.append([cs(struct.unpack_from("<Q", b, sp + 264 * j)[0]) for j in range(sn)])
            for j in range(sn): bones.setdefault(strands[-1][j], pout(pmerge(prd(b, sp + 264 * j + 8), UP)))
            sn = 0
        ss = size.get(sp, 272 * sn) // sn if sn else 272   # group / skirt / other: strand records (272 bytes as a rule)
        if sn and (ss < 12 or sp + ss * sn > len(b)):
            BAD.append("%s (type %x, %d strands at %d: not strand records)" % (name, typ, sn, sp)); sn = 0
        for s in range(sn):
            bp, bn = struct.unpack_from("<QI", b, sp + ss * s)
            if bn == 0 or bn > 64 or bp >= len(b):   # not a strand record (a layout this exporter does not know): skipped
                BAD.append("%s strand %d" % (name, s)); continue
            bs = size.get(bp, 264 * bn) // bn   # bone record stride (264; some strands point into a shared array)
            try: strands.append([cs(struct.unpack_from("<Q", b, bp + bs * j)[0]) for j in range(bn)])
            except (struct.error, ValueError, UnicodeDecodeError): BAD.append("%s strand %d" % (name, s)); continue
            if cl is not None: cl["levels"].append(0xff if t24 == 3 else b[u + 0x121 + s])   # Cuff: f42a0 sets all 32 to 0xff   # aligned with "strands" (skipped strands drop out of both)
            SP = pmerge(prd(b, sp + ss * s + 0xc), UP) if ss >= 0x78 else UP   # strand layer: P at record +0xc (f7d70)
            for j in range(bn): bones.setdefault(strands[-1][j], pout(pmerge(prd(b, bp + bs * j + 8), SP)))
        d = dict(name=name, type=typ, inertia=inertia, decay=decay, shape=shape, gain=gain, force=force,
                 r0=r0, r1=r1, strands=strands, bones=bones)
        if (typ & 0xffffff) == 9 and sn: d["sleeve"] = sleeve(b, u, sp, ss, sn, cs)
        if (typ & 0xffffff) == 0x101 and sn:
            k2 = skirt2(b, u, sp, ss, sn, cs)
            if k2: d["skirt2"] = k2
        if cl is not None: d["cloth"] = cl
        if t24 == 3: d["cuff"] = cuff(b, u, sn, cs)
        res.append(d)
    return res


def prd(b, o):
    """A P block (ec9d0's input): +0x04 inertia .. +0x18, +0x38 / +0x3c stretch, +0x40..+0x54 angle limits (deg),
    +0x64 part mask, +0x68 arm-scale word."""
    f = lambda k: struct.unpack_from("<f", b, o + k)[0]
    return dict({k: f(k) for k in range(4, 0x64, 4)}, pm=struct.unpack_from("<I", b, o + 0x64)[0], w68=struct.unpack_from("<i", b, o + 0x68)[0],
                r0=f(0x6c), r1=f(0x70),   # hand radii (ec9d0 -> particle +0x274 / +0x278 when w68 < 0; spec_a 6.1)
                fr=struct.unpack_from("<b", b, o)[0], nd=struct.unpack_from("<b", b, o + 1)[0], f80=list(struct.unpack_from("<10b", b, o + 0x80)),
                gd=struct.unpack_from("<b", b, o + 2)[0])   # P+2: ground offset (s8, cm; ec9d0:35 -> particle +0x1dc = P[2] x 0.01)


def pmerge(c, p):
    """eb880 (child over parent): floats < 0 inherit (+0x2c: < -1, +0x30 / +0x34: < -10); min limits <= -90 and max
    limits >= 90 inherit; +0x64 / +0x68 are ORed."""
    m = {}
    for k in range(4, 0x2c, 4): m[k] = c[k] if c[k] >= 0 else p[k]
    m[0x2c] = c[0x2c] if c[0x2c] >= -1 else p[0x2c]
    for k in (0x30, 0x34): m[k] = c[k] if c[k] >= -10 else p[k]
    for k in (0x38, 0x3c): m[k] = c[k] if c[k] >= 0 else p[k]
    for k in (0x40, 0x44, 0x48): m[k] = c[k] if c[k] > -90 else p[k]
    for k in (0x4c, 0x50, 0x54, 0x58, 0x5c, 0x60): m[k] = c[k] if c[k] < 90 else p[k]
    m["pm"] = c["pm"] | p["pm"]; m["w68"] = c["w68"] | p["w68"]
    for k in ("r0", "r1"): m[k] = c[k] if c[k] >= 0 else p[k]   # eb880.c 12-16: < 0 inherits
    m["fr"] = c["fr"] if c["fr"] >= 0 else p["fr"]; m["nd"] = c["nd"] if c["nd"] >= 0 else p["nd"]   # signed bytes, < 0 inherit
    m["f80"] = [0 if (a < 0 or q < 0) else (a | q) for a, q in zip(c["f80"], p["f80"])]   # P+0x80.. bytes: any < 0 -> 0, else OR
    m["gd"] = c["gd"] if c["gd"] != 0 else p["gd"]   # eb880: P+2 the child's when != 0, else the parent's
    return m


def pout(m):
    """Per bone, merged (unit -> strand -> bone): inertia, decay, shape, gain, force, stretch min / max (x bind length),
    limits min X Y Z, max X Y Z (deg), part mask, arm-scale word, then force frame P+0x00, physics node P+0x01, axial push
    P+0x18, contact P+0x2c, P+0x30 (tangential), P+0x34 (normal), flag bytes P+0x80..0x89 (ARC_COLLISION.md 3d)."""
    r = lambda x: round(x, 5)
    return [r(m[4]), r(m[8]), r(m[0xc]), r(m[0x10]), r(m[0x14]), r(m[0x38]), r(m[0x3c]),
            r(m[0x40]), r(m[0x44]), r(m[0x48]), r(m[0x4c]), r(m[0x50]), r(m[0x54]), m["pm"], m["w68"],
            m["fr"], m["nd"], r(m[0x18]), r(m[0x2c]), r(m[0x30]), r(m[0x34])] + m["f80"] + \
           [r(m[0x1c]), r(m[0x20]), r(m[0x24]), r(m[0x28])] + [r(m["r0"]), r(m["r1"])] + \
           [r(m[0x58]), r(m[0x5c]), r(m[0x60]), m["gd"]]   # 37..39: base angle offsets x / y / z (P+0x58 / 0x5c / 0x60, deg;
           # merged: the child's when < 90; ec9d0 -> particle +0x134.. -> ec7d0 / edb10). 40: P+2 ground offset (s8, cm; ec9d0:35
           # -> +0x1dc, added to the ground collider's height in d6180; merged: the child's when != 0). 35 / 36: hand radii r0 / r1 (P+0x6c /
           # +0x70, merged; spec_a 6.1). 31..34: P+0x1c side decay, +0x20 side shape weight, +0x24 near /
           # +0x28 far stiffness (f3f00 -> particle +0x2b0..+0x2bc; eb880 merge: < 0 inherit, pmerge's 4..0x28 loop)


def cuff(b, u, sn, cs):
    """PhysicsUnitCuff (type 3; f9600 / f98f0 / f42a0 / f9d70, spec_b E): before the cloth step each strand root is turned
    by two angles of a point on bone2 seen from bone1. rec +0x11c (u8 -> cloth +0x11d), +0x11d side (u8, f98f0 -> unit
    +0x8bc), +0x11e open row / no roll (u8; exported as "ring", the old name), +0x120 bone1 name ptr (unit +0x8c0), +0x128 bone2 name ptr (+0x8c4), +0x130 a (f32,
    the point's x on bone2), +0x134 + 16 i: 4 gains per strand (32 blocks; f98f0 swaps [0] / [1] when side == 1: "blocks" is
    as applied, "blocks_raw" as stored). cloth_raw_bytes: what the "cloth" dict held before (the raw bytes +0x11c..+0x120)."""
    nm = lambda o: (lambda p: cs(p) if 0 < p < len(b) else None)(struct.unpack_from("<Q", b, u + o)[0])
    side = b[u + 0x11d]; raw = [list(struct.unpack_from("<4f", b, u + 0x134 + 16 * i)) for i in range(min(max(sn, 0), 32))]
    app = [([k[1], k[0]] + k[2:]) if side == 1 else list(k) for k in raw]
    return dict(b11c=b[u + 0x11c], side=side, ring=b[u + 0x11e], bone1=nm(0x120), bone2=nm(0x128),
                a=struct.unpack_from("<f", b, u + 0x130)[0], blocks=app, blocks_raw=raw,
                cloth_raw_bytes=list(b[u + 0x11c:u + 0x121]))


def sleeve(b, u, sp, ss, sn, cs):
    """PhysicsUnitSleeve (type 9; ll3.exe ctor fa2d0, params fa8e0, per frame fb580 + faa00, ARC_PHYSICS.md 2):
    before the strands step, each strand's root bone is turned by the angles of an arm point in a frame bone.
    +0x140 / +0x141 flag bytes, +0x148 origin bone, +0x150 frame bone, +0x158 arm bone, +0x160 the point's x on the arm
    bone, +0x168 frame turn about X (deg); per strand (max 32) at +0x16c + 0x24 i: k_el (el <= 0), k_el (el > 0),
    k_az (az < 0), k_az (az >= 0), fade el0, el1, el2 (deg), slide t1, t2 (m)."""
    nm = lambda o: (lambda p: cs(p) if 0 < p < len(b) else None)(struct.unpack_from("<Q", b, u + o)[0])
    st = []
    for s in range(min(sn, 32)):
        bp, bn = struct.unpack_from("<QI", b, sp + ss * s)
        try: root = cs(struct.unpack_from("<Q", b, bp)[0]) if 0 < bn <= 64 else None
        except (struct.error, ValueError, UnicodeDecodeError): root = None
        st.append(dict(root=root, k=list(struct.unpack_from("<9f", b, u + 0x16c + 0x24 * s))))
    return dict(f0=b[u + 0x140], f1=b[u + 0x141], origin=nm(0x148), frame=nm(0x150), arm=nm(0x158),
                x=struct.unpack_from("<f", b, u + 0x160)[0], ang=struct.unpack_from("<f", b, u + 0x168)[0], strands=st)


def skirt2(b, u, sp, ss, sn, cs):
    """PhysicsUnitSkirt2 (type 0x101; ll3.exe init f8470, per frame f9200 -> f8cb0, ARC_PHYSICS.md): before the strands
    step, each strand's root bone is turned in the frame of a reference bone by the thighs' pitch and splay.
    +0x148 reference bone name (none: no turn), +0x150 per strand 24 bytes: u32 flags (bit 0: the larger pitch of the two
    thighs, bit 1: the smaller), f32 blend (<= -1 left thigh, >= 1 right, else lerp at blend / 2 + 1/2), k_pitch (pitch > 0),
    k_pitch (pitch <= 0), k_splay (splay > 0), k_splay (splay <= 0). None when the unit has no reference bone."""
    rp, bp = struct.unpack_from("<QQ", b, u + 0x148)
    if not (0 < rp < len(b)) or not (0 < bp < len(b)): return None
    st = []
    for s in range(sn):
        sbp, bn = struct.unpack_from("<QI", b, sp + ss * s)
        try: root = cs(struct.unpack_from("<Q", b, sbp)[0]) if 0 < bn <= 64 else None
        except (struct.error, ValueError, UnicodeDecodeError): root = None
        fl, bl, kp, kn, sp_, sn_ = struct.unpack_from("<If4f", b, bp + 0x18 * s)
        st.append(dict(root=root, flags=fl, blend=bl, k_pitch=[kp, kn], k_splay=[sp_, sn_]))
    return dict(ref=cs(rp), strands=st)


def entries(b):
    """ARC entries with the fields ll3.exe's archive traverser matches on (2de720 / 2de380): (tag, name, entry +4 u16 id,
    entry +0xc u8 kind, payload)."""
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    count = struct.unpack_from("<H", b, 6)[0]; pos = (0x30 + 4 * count + 0x1F) & ~0x1F; out = []
    for t, n, o, s, h in parse_arc(b):
        out.append((t, n, struct.unpack_from("<H", b, pos + 4)[0], b[pos + 0xc], b[o:o + s]))
        pos = (pos + 0x14 + max(struct.unpack_from("<H", b, pos + 0x0E)[0], 1) + 0x1F) & ~0x1F
    return out


def pick(es, i, kind):
    """2de4c0(arc, out, "bin", id, kind): the first entry of type "bin" with entry +4 == id and entry +0xc == kind."""
    for t, n, eid, k, b in es:
        if t == "bin" and eid == i and k == kind: return n, b
    return None, None


# f5670's switch: the unit classes it creates (low 24 bits); any other type falls to the default case and makes no unit
CREATED = set(range(0, 11)) | {0xc, 0xff, 0x101, 0x201, 0x202}


def recs(b, key):
    """(type, name) of every record in a BLBN unit table (none when the file has no such table)."""
    S = syms(b)
    if key not in S: return []
    lo, cnt = struct.unpack_from("<QI", b, S[key][0]); cs = lambda o: b[o:b.index(b"\0", o)].decode(); out = []
    for k in range(cnt):
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
        out.append((struct.unpack_from("<I", b, u)[0], cs(struct.unpack_from("<Q", b, u + 8)[0])))
    return out


def load(cn, dyn):
    """ll3.exe f4480 (physics module init), the unit side. The dress pack's dynamics (char +0x118, fe240: tag 'dyns' of the
    'drs0' pack) and the base pack's (char +0xb8, fdc00: tag 'dyns' of the 'base' pack = chr/cNN/cNN.pac dynamics.pac):
      1. dress (bin, id 0, kind 0) s_dynamics_data -> f5670 source 0; its header byte +0xc = c (signed)
      2. the same file's s_dynamics_data_post -> f5670 source 2
      3. dress (bin, 0, kind 1) s_hit_data -> f5ce0(.., 0)
      4. base (bin, id = c if c >= 0 else 0, kind 0) s_dynamics_data -> f5670 source 1: a record whose name equals a unit
         already in the list (sources 0 and 2, and earlier base records) is skipped
      5. base (bin, 0, kind 1) s_hit_data -> f5ce0(.., 1), only when c < 0 (f5ce0 then skips filled slots)
    f55a0 keeps the list sorted by source (stable): units step 0, then 1, then 2. Returns [(source, file, data, key, skip)]."""
    out = []; present = set()
    dn, db = pick(entries(dyn), 0, 0)
    c = 0
    if db is not None and db[:4] == b"BLBN":
        S = syms(db)
        if "s_dynamics_data" in S: c = struct.unpack_from("<b", db, S["s_dynamics_data"][0] + 0xc)[0]
        for key in ("s_dynamics_data", "s_dynamics_data_post"):
            for t, n in recs(db, key):
                if (t & 0xffffff) in CREATED: present.add(n)
        if "s_dynamics_data_post" in S: out.append((2, dn, db, "s_dynamics_data_post", ()))
    base = arc(open("/g/chr/c%02d/c%02d.pac" % (cn, cn), "rb").read())
    if "dynamics.pac" in base:
        bn, bb = pick(entries(base["dynamics.pac"]), c if c >= 0 else 0, 0)
        if bb is not None and bb[:4] == b"BLBN" and "s_dynamics_data" in syms(bb):
            skip = set()
            for k, (t, n) in enumerate(recs(bb, "s_dynamics_data")):
                if n in present: skip.add(k)
                elif (t & 0xffffff) in CREATED: present.add(n)
            out.append((1, "base:" + bn, bb, "s_dynamics_data", skip))
    return sorted(out, key=lambda x: x[0])


def main():
    out = sys.argv[1]
    folders = sys.argv[2:] or sorted(d for d in os.listdir(out) if d.startswith("c") and "_" in d)
    for f in folders:
        mid, ser = f[1:].split("_", 1); mid = int(mid)
        cn = mid if mid < 100 else mid - 90
        pac = "/g/chr/c%02d/%s/%s.pac" % (cn, ser, ser)
        if not os.path.exists(pac): print(f, "no pac", pac); continue
        pa = arc(open(pac, "rb").read())
        if "dynamics" not in pa: print(f, "no dynamics in", pac); continue
        dyn = arc(pa["dynamics"])
        us = []; del BAD[:]
        for n in sorted(dyn):
            if n.startswith("dynamics_data_"): us += units(dyn[n])
        n0 = len(us); extra = []
        # the base pack's hair units (source 1) and the dress pack's s_dynamics_data_post (source 2), after the outfit's own
        # units in the exe's step order; each carries "source" (the outfit's own units stay as before, without the key)
        for src, fn, b, key, skip in load(cn, pa["dynamics"]):
            add = units(b, key, skip)
            for u in add: u["source"] = src; u["file"] = fn if src == 1 else fn + ":" + key
            us += add; extra.append("%s %d" % ("base" if src == 1 else "post", len(add)) + (" (%d replaced by outfit units)" % len(skip) if skip else ""))
        json.dump({"units": us}, open(os.path.join(out, f, "phys.json"), "w"), indent=0)
        print(f, n0, "units", sum(len(u["strands"]) for u in us[:n0]), "strands", "+", ", ".join(extra) or "-",
              " ".join("%s:%x" % (u["name"], u["type"]) for u in us[:n0] if "skirt" in u["name"].lower() or u["type"] == 0x101),
              ("; skipped " + ", ".join(BAD)) if BAD else "")


if __name__ == "__main__":
    main()
