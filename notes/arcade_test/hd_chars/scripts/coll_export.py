"""Arcade outfit collision data -> coll.json next to each outfit's phys.json (ARC_COLLISION.md).

python -I coll_export.py <outfits dir> [folder ...]
  /g = the arcade game folder (read-only), /t = the SIF tools (pac_list), /s = this folder (phys_export.py is reused).
  Folders c<member>_<series> (default all). Reads chr/cNN/<series>/<series>.pac -> dynamics -> collision_data_*.bin
  and dynamics_data_*.bin, plus the base pack chr/cNN/cNN.pac -> dynamics.pac -> collision_data_*hair*.bin (ids < 32,
  which outfit units may also name).

Format (verified in ll3.exe, FUN_1400f5ce0 and the CharacterHit* classes; ARC_COLLISION.md):
  s_hit_data = {ptr desc[], i32 count}. desc (32 bytes): +0 name ptr, +8 i32 id (0..63, the collider's bit),
  +0x0c i32 priority, +0x10 i32 code (class), +0x18 record ptr. Pointers are file offsets.
  Units (dynamics_data, PHYSICS_FEASIBILITY.md 1): P block at unit +0x1c; P[+0xc0 + id] != 0 = the unit collides with
  collider id. Type 7 units (PhysicsUnitGenHit) are colliders themselves: P+0 id, P+4 priority, P+8 u8 closed,
  P+0xa u8 rows, P+0xb u8 cols, strands = 16-byte {name-ptr array, count}; a triangle grid over those bones.
  Particles are points (no radius in any hit test). P+0x6c / +0x70 (r0 / r1) are only read when i32 P+0x68 < 0, then
  with the forearm / hand bones (hand collision radii, which is which not traced).
Coordinates: arcade bone-local, metres, as stored. Unity (.arch bones): p_u = (-x, z, -y); a local rotation
  R_u = M R M^T (hd_export.py). Angles in degrees.

coll.json: {"colliders": [{name, id, priority, code, class, shape, bones: [..], offsets: [[x,y,z],..], radii: [..],
  flags: {..}, params: {..}}], "links": [{unit, type, colliders: [names], mask_bytes: {id: value}, flags80: [..],
  hands: {mask, r0, r1}}], "limits": {unit: {"unit": [min xyz, max xyz], "bones": {bone: [min xyz, max xyz]}}},
  "missing_bones": [..], "dead_ids": [ids masks name but no file fills], "other_ids": {id: [GenHit / ManualHit units still not
  exported as colliders (base records f5670 skips by name)]}}; per collider "slot": true when f4480 leaves it in its id's slot
  (open_points_fix.md 3). Per link also "dead_ids" (unit, "bone:N", "strand:N"); dead ids get no collider name.
"""
import sys, os, json, struct
sys.path.insert(0, "/t")
sys.path.insert(0, "/s")
from phys_export import arc, syms, load

def _rb(path):
    """plain bytes of a data file, plain or packed (SZPK: tools/arcade/szpack.py, the player's PackedFile.cs format)"""
    b = open(path, "rb").read()
    if b[:4] != b"SZPK": return b
    import os, sys
    d = os.path.dirname(os.path.abspath(__file__))
    while not os.path.isfile(os.path.join(d, "tools", "arcade", "szpack.py")) and os.path.dirname(d) != d: d = os.path.dirname(d)
    sys.path.insert(0, os.path.join(d, "tools", "arcade")); import szpack
    return szpack.unpack_bytes(b)


CLASS = {0: "Ground", 1: "Back", 4: "Flat3", 5: "Sphere2", 6: "Hip", 7: "Legs", 8: "LowerLegs", 9: "Hoop",
         10: "LegLinkedHoop", 11: "Hoop", 12: "Sphere2", 13: "Shoulders", 14: "Hoop", 15: "Hoop", 17: "Hoop",
         18: "LegsLong", 20: "Front2", 21: "UpperArm", 22: "UpperArm", 24: "Hoop", 25: "Hoop", 26: "Hoop", 27: "Hoop",
         0xff: "Dummy", 0x100: "Sphere2", 0x200: "Hoop", 0x201: "LegLinkedHoop", 0x202: "HoopST", 0x280: "Hoop",
         0x300: "Back2", 0x301: "Back2", 0x400: "Flat3", 0x401: "Flat3S", 0x402: "Flat3S", 0x500: "Legs"}
SHORT_BONE = {5: "Bip001_Head", 9: "Bip001_Hips", 10: "Bip001_Hips", 11: "Bip001_Neck", 12: "Bip001_Neck",
              14: "Bip001_LeftHand", 15: "Bip001_RightHand", 17: "Bip001_Spine1", 24: "Bip001_LeftForeArm",
              25: "Bip001_RightForeArm", 26: "Bip001_Head", 27: "Bip001_Spine"}
FIXED_BONES = {   # classes whose bones are built in (ll3.exe tables 8539b0, 84d3e8, 853a20, 8539d8, e70e0)
    "Legs": ["Bip001_Hips", "Bip001_LeftUpLeg", "Bip001_RightUpLeg", "Bip001_LeftLeg", "Bip001_RightLeg"],
    "LegsLong": ["Bip001_Hips", "Bip001_LeftUpLeg", "Bip001_RightUpLeg", "Bip001_LeftLeg", "Bip001_RightLeg"],
    "LowerLegs": ["Bip001_Hips", "Bip001_LeftUpLeg", "Bip001_LeftLeg", "Bip001_LeftFoot", "Bip001_L_Toe0Nub",
                  "Bip001_RightUpLeg", "Bip001_RightLeg", "Bip001_RightFoot", "Bip001_R_Toe0Nub"],
    "Back": ["Bip001_Spine", "Bip001_Spine1", "Bip001_Head", "Bip001_Hips"],
    "Shoulders": ["Bip001_Spine1"], "Front2": ["Bip001_Spine1"], "Hip": ["Bip001_Hips", "Bip001_Spine"],
    "Ground": []}
# Flat3 triangle tables (FUN_1400dfec0, rows by flags 0..5): (faces, n bones, n nodes, n faces)
F3_FACES = {"d0": [(0, 2, 1), (3, 1, 2)], "b0": [(0, 3, 1), (0, 2, 3), (4, 1, 3), (4, 3, 2)],
            "80": [(0, 3, 1), (0, 4, 3), (0, 2, 4), (5, 1, 3), (5, 3, 4), (5, 4, 2)]}
F3_ROWS = [("d0", 2, 3, 1), ("d0", 3, 4, 2), ("b0", 2, 4, 2), ("b0", 3, 5, 4), ("80", 2, 5, 3), ("80", 3, 6, 6)]
FRONT2_TRIS = [(12, 14, 13), (2, 12, 13), (8, 14, 12), (12, 1, 7), (12, 2, 1), (12, 7, 8), (1, 2, 3), (7, 9, 8),
               (1, 3, 0), (7, 6, 9), (0, 6, 1), (6, 7, 1), (2, 13, 4), (8, 10, 14), (3, 4, 5), (9, 11, 10),
               (2, 4, 3), (8, 9, 10), (3, 5, 0), (9, 6, 11), (13, 14, 15), (14, 16, 15), (4, 13, 15), (10, 16, 14),
               (5, 15, 0), (11, 6, 16)]   # FUN_1400de8b0 table (20 faces, 26 with the Spine nodes)
BACK_TRIS = [(6, 0, 3), (6, 12, 0), (6, 3, 13), (0, 12, 1), (3, 4, 13), (7, 3, 0), (7, 0, 8), (7, 9, 3), (0, 1, 8),
             (3, 9, 4), (6, 13, 12), (12, 13, 16), (12, 16, 14), (13, 15, 16), (12, 2, 1), (13, 4, 5), (12, 14, 2),
             (13, 5, 15), (2, 14, 10), (5, 11, 15), (1, 10, 8), (4, 9, 11), (1, 2, 10), (4, 11, 5)]   # FUN_1400dce40


def fl(b, o, n): return [round(x, 6) for x in struct.unpack_from("<%df" % n, b, o)]


class File:
    def __init__(s, b):
        s.b = b; s.S = syms(b); s.size = {o: z for o, z in s.S.values()}
        i = b.rfind(b"POF0"); n = struct.unpack_from("<I", b, i + 12)[0]
        s.ptrs = set(struct.unpack_from("<%dI" % n, b, i + 16))

    def cs(s, o): return s.b[o:s.b.index(b"\0", o)].decode(errors="replace")

    def name_at(s, o):   # name pointer stored at file offset o (None when that slot is not a pointer)
        if o not in s.ptrs: return None
        return s.cs(struct.unpack_from("<Q", s.b, o)[0])


def hoop(F, bone, aim, full, inside, extra=None):
    """F: the 88-byte Hoop record layout (bytes). Tapered elliptic capsule along local X (FUN_1400d75f0 / d71f0 / d6a10)."""
    off = fl(F, 8, 3); a, bb, xmax, xmin, cone = fl(F, 0x14, 5); rot = fl(F, 0x28, 3)
    p = dict(x_max=xmax, x_min=xmin, cone_deg=cone, rot_deg=rot, aim_offset=fl(F, 0x40, 3), up=fl(F, 0x4c, 3),
             inside=inside, offset_before_aim=full)
    if extra: p.update(extra)
    bones = [bone] + ([aim] if aim else [])
    offs = [off] + ([p["aim_offset"]] if aim else [])
    return dict(shape="hoop", bones=bones, offsets=offs, radii=[a, bb], params=p)


def short_to_full(d):
    """Short Hoop data (codes 9..27, 21/22, 10) -> the 88-byte layout, as FUN_1400d7020 builds it."""
    return (b"\0" * 8 + d[0:0x20] + struct.pack("<f", 0) + d[0x20:0x28] + b"\0" * 4 + d[0x28:0x30]
            + struct.pack("<6f", 0, 0, 0, 1, 0, 0))


def collider(f, nm, cid, pri, code, rp):
    b = f.b; cls = CLASS.get(code, "unknown"); size = f.size.get(rp, 0); d = b[rp:rp + size] if size > 0 else b""
    c = dict(name=nm, id=cid, priority=pri, code=code, **{"class": cls}, flags={})
    try:
        if code in (5, 12):   # Sphere2 on a built-in bone: offset xyz, r0 r1 r2
            off = fl(d, 0, 3); r0, r1, r2 = fl(d, 12, 3)
            c.update(shape="ellipsoid", bones=[SHORT_BONE[code]], offsets=[off], radii=[r2, r1, r0])
        elif code == 0x100:   # Sphere2: +0 bone, +8 offset, +0x14 r0 (local Z), +0x18 r1 (Y), +0x1c r2 (X)
            off = fl(d, 8, 3); r0, r1, r2 = fl(d, 0x14, 3)
            c.update(shape="ellipsoid", bones=[f.name_at(rp)], offsets=[off], radii=[r2, r1, r0])
        elif code in (0x200, 0x202, 0x280, 0x201):
            c.update(hoop(d, f.name_at(rp), f.name_at(rp + 0x38), True, code == 0x280))
            if code == 0x202: c["flags"]["hoop_st"] = True   # HoopST: own vtable, test not traced
            if code == 0x201: c["params"]["leg_link"] = fl(d, 0x58, 5); c["params"]["leg_link_angle"] = fl(d, 0x24, 1)[0]
        elif code in (9, 11, 14, 15, 17, 24, 25, 26, 27, 10):
            F = short_to_full(d[:0x30].ljust(0x30, b"\0"))
            c.update(hoop(F, SHORT_BONE[code], f.name_at(rp + 0x28), False, False))
            if code == 10:   # LegLinkedHoop: follows the thighs (Bip001_LeftUpLeg / RightUpLeg), FUN_1400d8b70
                c["params"]["leg_link"] = fl(d, 0x30, 5)
                c["bones"] += ["Bip001_LeftUpLeg", "Bip001_RightUpLeg"]
        elif code in (21, 22):   # UpperArm: Hoop in a frame built from the arm bones (FUN_1400d84e0 / d8600)
            F = short_to_full(d[:0x30])
            side = "Left" if code == 21 else "Right"
            h = hoop(F, "Bip001_%sArm" % side, f.name_at(rp + 0x28), False, False,
                     dict(frame="Bip001_%sArm -> Bip001_%sForeArm (twist-corrected arm frame)" % (side, side),
                          lift=fl(d, 0x30, 2)))
            h["bones"].insert(1, "Bip001_%sForeArm" % side); h["offsets"].insert(1, [0.0, 0.0, 0.0])
            c.update(h)
        elif code == 6:   # Hip: 4 rings along Hips->Spine (X aimed at Spine): x, centre y, centre z, radius z, radius y
            rings = [fl(d, 20 * k, 5) for k in range(4)]
            c.update(shape="hip_rings", bones=["Bip001_Hips", "Bip001_Spine"], offsets=[r[:3] for r in rings],
                     radii=[[r[4], r[3]] for r in rings], params=dict(rings_x_cy_cz_rz_ry=rings))
        elif code in (0x400, 0x401, 0x402, 4):   # Flat3: triangles over points on up to 3 bones (FUN_1400e0170)
            if code == 4:
                p = struct.unpack_from("<8f", d)
                F = struct.pack("<3Q", 0, 0, 0) + struct.pack("<15f", 0, p[5], p[4], p[2], p[3], p[0], -1.0, p[3], 0,
                                                             -p[2], p[3], p[1], 0, p[7], p[6])
                bones = ["Bip001_Spine1"] * 3
            else:
                F = d; bones = [f.name_at(rp + 8 * k) for k in range(3)]
            g = lambda o: struct.unpack_from("<f", F, o)[0]
            fla = (1 if (g(0x48) or g(0x4c) or g(0x50)) else 0) | (4 if g(0x30) > 0 else (2 if g(0x30) == 0 else 0))
            nodes = [(0, g(0x1c), g(0x20), g(0x18)), (1, g(0x40), g(0x44), g(0x3c)), (1, g(0x28), g(0x2c), g(0x24))]
            if fla & 4: nodes += [(1, g(0x34), g(0x38), -g(0x30)), (1, g(0x34), g(0x38), g(0x30))]
            elif fla & 2: nodes += [(1, g(0x34), g(0x38), g(0x30))]
            if fla & 1: nodes += [(2, g(0x4c), g(0x50), g(0x48))]
            tab, nb, nn, nf = F3_ROWS[fla]
            bones = bones[:nb]
            c.update(shape="tri_mesh", bones=bones, offsets=[[round(x, 6) for x in n[1:]] for n in nodes], radii=[],
                     params=dict(node_bone=[n[0] for n in nodes], tris=F3_FACES[tab][:nf], mesh_flags=fla,
                                 arm_linked=code in (0x401, 0x402)))
            if len(nodes) != nn: c["flags"]["node_count_mismatch"] = [len(nodes), nn]
        elif code in (7, 0x500, 18):   # Legs: u32 flags, then left / right leg blocks of 20 floats (FUN_1400e2eb0)
            fls = struct.unpack_from("<I", d)[0]
            L = fl(d, 4, 20); R = fl(d, 0x54, 20)
            name = lambda v: dict(thigh_pt=v[0:3], r_a=v[3:5], knee_pt=v[5:8], r_b=v[8:10], p10_13=v[10:14],
                                  p14_16=v[14:17], r_main=v[17], p18=v[18], p19=v[19])
            c.update(shape="legs", bones=FIXED_BONES["Legs"], offsets=[L[0:3], L[5:8], R[0:3], R[5:8]],
                     radii=[L[17], R[17]], params=dict(left=name(L), right=name(R), raw_left=L, raw_right=R),
                     flags=dict(bits=fls, no_left=bool(fls & 1), no_right=bool(fls & 2), b2=bool(fls & 4),
                                b3=bool(fls & 8), b29=bool(fls & 0x20000000), b30=bool(fls & 0x40000000)))
            # the hull per leg (e2d00, e3bc0, e1fe0, e23a0; ARC_COLLISION.md Legs): thigh point in the UpLeg frame turned by
            # turn_z / turn_y, knee point at the knee in the UpLeg rotation, each moved by an offset in the frame between the
            # legs; radius r_thigh .. r_knee along thigh -> knee with cosine end caps. Right leg: z of points and offsets negated.
            hull = lambda v: dict(thigh=v[0:3], knee=v[5:8], off_thigh=v[10:13], r_thigh=v[13], off_knee=v[14:17],
                                  r_knee=v[17], turn_z=v[18], turn_y=v[19])
            c["params"]["hull_left"] = hull(L); c["params"]["hull_right"] = hull(R)
            if code == 18: c["params"]["extra_raw"] = fl(d, 0xa4, (size - 0xa4) // 4)
        elif code == 8:   # LowerLegs (e70e0, e6800, e6ab0, hit e7350 -> the Hoop test d6a10): u32 flags, two 20-float blocks
            fls = struct.unpack_from("<I", d)[0]
            L = fl(d, 4, 20); R = fl(d, 0x54, 20)
            low = lambda v: dict(thigh=v[0:3], knee=v[5:8], r=v[13], beyond_foot=v[17])
            c.update(shape="lower_legs", bones=FIXED_BONES["LowerLegs"], offsets=[L[0:3], L[5:8], R[0:3], R[5:8]],
                     radii=[L[13], R[13]], params=dict(left=low(L), right=low(R), raw_left=L, raw_right=R),
                     flags=dict(bits=fls, no_left=bool(fls & 1), no_right=bool(fls & 2), b30=bool(fls & 0x40000000)))
        elif code == 0:   # Ground (FUN_1400d6100): one float, the floor height
            c.update(shape="plane", bones=[], offsets=[], radii=[], params=dict(height=fl(d, 0, 1)[0]))
        elif code in (20, 1):   # Front2 (FUN_1400debe0) / Back (FUN_1400e7570 + dd110): triangle mesh, partly decoded
            p = struct.unpack_from("<%df" % (size // 4), d)
            if code == 20:
                nb = 2 if p[46] > 0 else 1; bones = ["Bip001_Spine1", "Bip001_Spine"][:nb]
                nodes = [(-1, p[7], p[8], -p[6]), (-1, p[10], p[11], -p[9]), (-1, p[16], p[17], -p[15]),
                         (-1, p[22], p[23], p[21]), (-1, p[41], -p[39], p[40]), (-1, p[45], p[44], p[40]),
                         (-1, p[7], p[8], p[6]), (-1, p[10], p[11], p[9]), (-1, p[13], p[14], p[12]),
                         (-1, p[19], p[20], -p[18]), (-1, p[38], p[36], p[37]), (-1, p[43], -p[42], p[37]),
                         (0, p[5], p[4], 0), (0, p[3], p[0], -p[2]), (0, p[3], p[1], p[2])]
                if nb == 2: nodes += [(1, p[48], p[46], -p[47]), (1, p[48], p[46], p[47])]
                tris = FRONT2_TRIS[:26 if nb == 2 else 20]
            else:
                bones = FIXED_BONES["Back"]
                nodes = [(-1, p[8], p[9], p[7]), (-1, p[11], p[12], -p[10]), (-1, p[14], p[15], p[13]),
                         (-1, p[8], p[9], -p[7]), (-1, p[11], p[12], p[10]), (-1, p[14], p[15], -p[13]),
                         (1, 0, -p[0], 0), (2, p[25], -p[24], 0), (2, p[23], -p[21], p[22]), (2, p[23], -p[21], -p[22]),
                         (-2, 0, 0, 0), (-2, 0, 0, 0), (3, p[18], -p[16], p[17]), (3, p[18], -p[16], -p[17]),
                         (-2, 0, 0, 0), (-2, 0, 0, 0), (3, p[20], -p[19], 0)]
                tris = BACK_TRIS
            c.update(shape="tri_mesh", bones=bones, offsets=[[round(x, 6) for x in n[1:]] for n in nodes], radii=[],
                     params=dict(node_bone=[n[0] for n in nodes], tris=tris, raw=[round(x, 6) for x in p],
                                 note="node_bone -1: bone not set at load (class-computed frame, not traced); "
                                      "-2: node moved every frame by the class (not traced)"))
            c["flags"]["partly_decoded"] = True
        elif code == 0xff:
            c.update(shape="none", bones=[], offsets=[], radii=[])
        else:   # Back, Back2, Front2, Shoulders, LowerLegs, Ground: not decoded, raw floats + named bones
            bones = [f.name_at(rp + o) for o in range(0, size, 8) if f.name_at(rp + o)] or FIXED_BONES.get(cls, [])
            c.update(shape="other", bones=bones, offsets=[], radii=[],
                     params=dict(raw=[None if (rp + 4 * k) in f.ptrs or (rp + 4 * k - 4) in f.ptrs else
                                      round(struct.unpack_from("<f", d, 4 * k)[0], 6) for k in range(size // 4)]))
            c["flags"]["not_decoded"] = True
    except Exception as e:   # a record this exporter does not know
        c.update(shape="error", bones=[], offsets=[], radii=[], params=dict(error=repr(e)))
    return c


def hit_file(b, source):
    f = File(b); out = []
    lo, cnt = struct.unpack_from("<QI", b, f.S["s_hit_data"][0])
    for k in range(cnt):
        e = lo + 32 * k
        nm = f.cs(struct.unpack_from("<Q", b, e)[0]); cid, pri, code = struct.unpack_from("<iii", b, e + 8)
        rp = struct.unpack_from("<Q", b, e + 0x18)[0]
        c = collider(f, nm, cid, pri, code, rp); c["source"] = source; out.append(c)
    return out


def dyn_file(b, source, last=None, key="s_dynamics_data", skip=()):
    """-> (GenHit colliders, links, limits, last) from one dynamics_data file. last: the unit stepped before the next GenHit
    unit (f68f0 runs the units in list order); it carries over from the previous dynamics_data file of the same outfit
    (audit 3 M-6: it was reset per file; no outfit of the 207 has more than one series dynamics_data file, so no output
    changed)."""
    f = File(b); cols = []; links = []; lim = {}
    lo, cnt = struct.unpack_from("<QI", b, f.S[key][0])
    for k in range(cnt):
        if k in skip: continue   # phys_export.load: a base record f5670 does not create (its name is loaded)
        u = struct.unpack_from("<Q", b, lo + 8 * k)[0]
        typ, = struct.unpack_from("<I", b, u); name = f.cs(struct.unpack_from("<Q", b, u + 8)[0])
        if (typ & 0xffffff) not in (7, 0x201, 0x202): last = name
        sp, sn = struct.unpack_from("<QI", b, u + 0x10); P = u + 0x1c
        if (typ & 0xffffff) == 7:   # PhysicsUnitGenHit (FUN_1400fca40) -> CharacterHitMesh code 0x10
            cid, pri = struct.unpack_from("<ii", b, P); closed, _, rows, colsn = struct.unpack_from("<4B", b, P + 8)
            grid = []
            for s in range(sn):
                ap, an = struct.unpack_from("<QI", b, sp + 16 * s)
                grid.append([f.name_at(ap + 8 * j) for j in range(an)])
            prm = dict(rows=rows, cols=colsn, grid=grid, raw=fl(b, P + 0xc, 13))
            prm["after_unit"] = last   # its slot (fcd20 -> d99b0) rebuilds the mesh from the bones the units before it wrote this step
            # db8a0 / db560: per cell (r < rows, c < cols) the node offset float3 at P+0x1c + 12 (32 r + c) (arcade bone-local, m)
            # and the diagonal byte at P+0x301c + 32 r + c (bit 0: which diagonal splits the cell). Only when the record spans
            # them (P+0x341c inside the file and no other unit record starts inside it).
            units = [struct.unpack_from("<Q", b, lo + 8 * q)[0] for q in range(cnt)]
            if P + 0x341c <= len(b) and not any(u < o < P + 0x341c for o in units):
                prm["cell_offsets"] = [[[round(x, 6) for x in struct.unpack_from("<3f", b, P + 0x1c + 12 * (32 * r + c))] for c in range(colsn)] for r in range(rows)]
                prm["diag"] = [[b[P + 0x301c + 32 * r + c] for c in range(colsn)] for r in range(rows)]
            cols.append(dict(name=name, id=cid, priority=pri, code=0x10, **{"class": "Mesh"}, shape="grid_mesh",
                             bones=sorted({x for r in grid for x in r if x}), offsets=[], radii=[],
                             flags=dict(closed=bool(closed)), source=source, params=prm))
            continue
        if (typ & 0xffffff) in (0x201, 0x202):   # PhysicsUnitManualHit (FUN_1400fcd50): a collider, not a physics unit.
            # unit +0x10 i32 id, +0x14 i32 priority, +0x18 record ptr (hit +0x38 / +0x40 / init arg); 0x201 builds a
            # CharacterHitSphere2 (code 0x100, d6340), 0x202 a CharacterHitHoop (code 0x200: d6f10 mode 0, +0x13c = 1)
            cid, pri, rp = struct.unpack_from("<iiQ", b, u + 0x10)
            c = collider(f, name, cid, pri, 0x100 if (typ & 0xffffff) == 0x201 else 0x200, rp)
            c["source"] = source; c["flags"]["manual_hit_unit"] = True; cols.append(c)
            # its slot (fcd20, vtable 0x2b708 slot1+2) is the only place its frame is built: f5c40 sets the table's +0x174 for
            # it (fcd50 passes 1), so f68f0's collider loop skips it; it reads the bone table as the units before it wrote it
            # this step (night I: Leah d200 c22_spad_l_hit W = the same call's written top_sholder_L_DM_02_end frame, 0.0000)
            c.setdefault("params", {})["after_unit"] = last
            continue
        m = b[P + 0xc0:P + 0x100]
        hands = None
        if struct.unpack_from("<i", b, P + 0x68)[0] < 0:
            hands = dict(mask=struct.unpack_from("<I", b, P + 0x68)[0], r0=fl(b, P + 0x6c, 1)[0], r1=fl(b, P + 0x70, 1)[0])
        # per-bone overrides of the collider bytes (bone record = name ptr + 256-byte P)
        bone_masks = {}
        recs = []; srec = {}
        if (typ & 0xffffff) in (0, 5, 8, 10):   # f5670: chains (0, 5), ChainAv2 (8) and DblChain (10, f70b0: the same bone array, 0x108 records) hold the bones themselves
            recs = [sp + 264 * j for j in range(sn)]
        else:
            ss = f.size.get(sp, 272 * sn) // sn if sn else 272
            if ss >= 12 and sp + ss * sn <= len(b):
                for s in range(sn):
                    bp, bn = struct.unpack_from("<QI", b, sp + ss * s)
                    if 0 < bn <= 64 and bp < len(b):
                        bs = f.size.get(bp, 264 * bn) // bn
                        if bs >= 264:
                            recs += [bp + bs * j for j in range(bn)]
                            for j in range(bn): srec[bp + bs * j] = sp + ss * s + 0xc   # the strand's P (f7d70: eb880(strand +0xc, unit P))
        bl = {}; bnode = {}; bpm = {}; strand_masks = {}; merged = {}; mframe = {}; mnode = {}; mlim = {}
        sb8 = lambda o: struct.unpack_from("<b", b, o)[0]
        for r in recs:
            bn_ = f.name_at(r)
            if not bn_: continue
            # eb880 exactly, bone over (strand over unit) (f7d70, ebdd0): a collider byte is 0 when either side is negative
            # (signed), else the OR; frame P+0 / node P+1 (signed) inherit when < 0; limits min inherit when <= -90, max when >= 90
            lay = [P] + ([srec[r]] if r in srec else []) + [r + 8]
            mb = bytearray(b[P + 0xc0:P + 0x100]); fr = sb8(P); nd = sb8(P + 1); lm = fl(b, P + 0x40, 6)
            for q in lay[1:]:
                cb = b[q + 0xc0:q + 0x100]
                mb = bytearray(0 if (cb[i] >= 128 or mb[i] >= 128) else (cb[i] | mb[i]) for i in range(64))
                if sb8(q) >= 0: fr = sb8(q)
                if sb8(q + 1) >= 0: nd = sb8(q + 1)
                ql = fl(b, q + 0x40, 6)
                lm = [ql[i] if ql[i] > -90 else lm[i] for i in range(3)] + [ql[i] if ql[i] < 90 else lm[i] for i in range(3, 6)]
            merged[bn_] = {i: mb[i] for i in range(64) if mb[i]}; mframe[bn_] = fr; mnode[bn_] = nd; mlim[bn_] = lm
            nd_ = struct.unpack_from("<b", b, r + 8 + 1)[0]
            if nd_ >= 0: bnode[bn_] = nd_
            bm = bytearray(b[r + 8 + 0xc0:r + 8 + 0x100]); pm_ = struct.unpack_from("<I", b, r + 8 + 0x64)[0]
            if r in srec:   # strand layer (f7d70: eb880(strand P, unit P), then the bone): part mask ORed; its collider bytes kept apart
                sb = b[srec[r] + 0xc0:srec[r] + 0x100]
                if any(sb): strand_masks[bn_] = {i: sb[i] for i in range(64) if sb[i]}
                pm_ |= struct.unpack_from("<I", b, srec[r] + 0x64)[0]
            if any(bm): bone_masks[bn_] = {i: bm[i] for i in range(64) if bm[i]}
            if pm_: bpm[bn_] = pm_
            mn = fl(b, r + 8 + 0x40, 6)
            if any(abs(x) != 90 for x in mn): bl[bn_] = [mn[:3], mn[3:]]
        ul = fl(b, P + 0x40, 6)
        lim[name] = dict(unit=[ul[:3], ul[3:]], bones=bl, merged={k: [v[:3], v[3:]] for k, v in mlim.items()})
        # P+0x00 force frame, P+0x01 (signed) the physics node of the gain term (index into the character's 15 nodes,
        # ll3.exe f5110; ebdd0 takes a bone's own value when >= 0): fv += (anim - node X axis) * gain * w^2 (eead0, ea500, ea630)
        links.append(dict(unit=name, type=typ, frame=struct.unpack_from("<b", b, P)[0], node=struct.unpack_from("<b", b, P + 1)[0], bone_nodes=bnode,
                          merged_masks=merged, merged_frame=mframe, merged_node=mnode,
                          part_mask=struct.unpack_from("<I", b, P + 0x64)[0] | ((0x20000000 if b[u + 0x11e] == 1 else 0) | (b[u + 0x11d] << 16)
                                                                               if (typ & 0xffffff) in (2, 3, 9, 0xc, 0x101) else 0),   # f7d70 (fa8.c 114-119), cloth types
                          bone_part_masks=bpm, strand_masks=strand_masks,
                          ids={i: m[i] for i in range(64) if m[i]},
                          flags80=list(b[P + 0x80:P + 0x8a]), hands=hands, bone_masks=bone_masks, source=source))
    return cols, links, lim, last


def other_ids(b):
    """Collider ids a BLBN file registers that this exporter does not export as colliders: type 7 GenHit and 0x201 / 0x202
    ManualHit units in s_dynamics_data (base pack hair files) and s_dynamics_data_post (f4480 loads it with f5670 mode 2:
    head accessories of 10 outfits). Each of these units reaches f5c40 (fca40, fcd50), the only place a collider slot is
    filled besides f5ce0 (s_hit_data) and the default ground (Ghidra callers of f5c40: f4480, f5ce0, fca40, fcd50)."""
    f = File(b); out = {}
    for key in ("s_dynamics_data", "s_dynamics_data_post"):
        if key not in f.S: continue
        lo, cnt = struct.unpack_from("<QI", b, f.S[key][0])
        for k in range(cnt):
            u = struct.unpack_from("<Q", b, lo + 8 * k)[0]; t = struct.unpack_from("<I", b, u)[0] & 0xffffff
            nm = f.cs(struct.unpack_from("<Q", b, u + 8)[0])
            if t == 7: out.setdefault(struct.unpack_from("<i", b, u + 0x1c)[0], []).append(key + ":" + nm)
            elif t in (0x201, 0x202): out.setdefault(struct.unpack_from("<i", b, u + 0x10)[0], []).append(key + ":" + nm)
    return out


def arch_nodes(path):
    try:
        b = _rb(path)
        if b[:4] != b"ARCH": return None
        p = 8; n = struct.unpack_from("<i", b, p)[0]; p += 4; out = set()
        for _ in range(n):
            l = b[p]; out.add(b[p + 1:p + 1 + l].decode()); p += 1 + l + 4 + 40
        return out
    except OSError:
        return None


def main():
    out = sys.argv[1]
    folders = sys.argv[2:] or sorted(d for d in os.listdir(out) if d.startswith("c") and "_" in d)
    total = dict(ok=0, fail=0, nocoll=0, unresolved=0, colliders=0, not_decoded=0, partly=0, classes={})
    for fo in folders:
        mid, ser = fo[1:].split("_", 1); mid = int(mid)
        cn = mid if mid < 100 else mid - 90
        pac = "/g/chr/c%02d/%s/%s.pac" % (cn, ser, ser)
        if not os.path.exists(pac): print(fo, "no pac", pac); total["fail"] += 1; continue
        dyn = arc(arc(open(pac, "rb").read())["dynamics"])
        base = arc(open("/g/chr/c%02d/c%02d.pac" % (cn, cn), "rb").read())
        bdyn = arc(base["dynamics.pac"]) if "dynamics.pac" in base else {}
        cols, links, lim, other = [], [], {}, {}
        base_hits, dress_hits, unit_cols = [], [], []   # f4480 steps 5, 3, 1 (slot order below)
        for n in sorted(bdyn):
            if n.startswith("collision_data"): c = hit_file(bdyn[n], "base:" + n); cols += c; base_hits += c
            if n.startswith("dynamics_data"):
                for i, v in other_ids(bdyn[n]).items(): other.setdefault(i, []).extend("base:" + n + ":" + x for x in v)
        coll_files = [n for n in sorted(dyn) if n.startswith("collision_data")]
        for n in coll_files: c = hit_file(dyn[n], n); cols += c; dress_hits += c
        last = None
        for n in sorted(dyn):
            if n.startswith("dynamics_data"):
                c, l, m, last = dyn_file(dyn[n], n, last); cols += c; unit_cols += c; links += l; lim.update(m)
                for i, v in other_ids(dyn[n]).items():
                    if any(x.startswith("s_dynamics_data_post:") for x in v): other.setdefault(i, []).extend(n + ":" + x for x in v if "_post:" in x)
        # the units phys_export appends (base pack hair, source 1; the dress pack's s_dynamics_data_post, source 2; f4480 /
        # f5670, phys_export.load): their links go after the outfit's in "links", marked "source_id" (1 / 2; ArcSwing links
        # units by name, so with the SIFAS head they link nothing that steps). A base link's merged_masks are the ones
        # hairlinks.json holds for that unit (same file, same dyn_file merge), so ArcSwingHair, which reads a "links" unit of a
        # base hair unit's name as its replacement, gets the same masks. Their limits: "limits_base".
        # Their GenHit / ManualHit units are colliders too (open_points_fix.md 3): f5670 creates them (fca40 / fcd50, each
        # ends in f5c40, which fills slot = id and replaces the slot's record), base records skipped by name as phys_export.load
        # says. A GenHit's after_unit carries over the step order (units step source 0, then 1, then 2: f55a0), so `last`
        # continues from the outfit's own units. Exported with "source_id" 1 / 2.
        links_b, lim_b, cols_b = [], {}, {1: [], 2: []}
        skipped = set()   # base records f5670 does not create (a unit of that name is already loaded): no collider in the arcade
        for src, fn, bb, key, skip in load(cn, arc(open(pac, "rb").read())["dynamics"]):
            _c, l, m, last = dyn_file(bb, fn if src == 1 else fn + ":" + key, last, key, skip)
            for x in l: x["source_id"] = src
            for x in _c: x["source_id"] = src
            links_b += l; lim_b.update({k: v for k, v in m.items() if any(x["unit"] == k for x in l)}); cols_b[src] += _c
            if src == 1 and skip:
                fb = File(bb); lo_, cnt_ = struct.unpack_from("<QI", bb, fb.S[key][0])
                for k in skip: skipped.add(fb.cs(struct.unpack_from("<Q", bb, struct.unpack_from("<Q", bb, lo_ + 8 * k)[0] + 8)[0]))
        cols += cols_b[2] + cols_b[1]
        exported = {c["name"] for c in cols_b[1] + cols_b[2]}
        # other_ids lists only what the arcade registers and this file does not hold. A base GenHit / ManualHit that f5670 skips
        # by name (the outfit's own unit of that name, e.g. the Dummy c03_pony_root_hit of 9 Kotori outfits) is never created
        # (12-08, overnight/hair_1208.md item 2: it was listed here as if it were a missing collider)
        other = {i: [x for x in v if x.split(":")[-1] not in exported and not (x.startswith("base:") and x.split(":")[-1] in skipped)]
                 for i, v in other.items()}
        other = {i: v for i, v in other.items() if v}
        # Slot owner per id, in f4480's order (fn/f4480.c; f5c40 replaces, f5ce0 with param 1 skips a filled slot):
        #   1. dress s_dynamics_data units (f5670 source 0): GenHit / ManualHit -> f5c40
        #   2. dress s_dynamics_data_post units (source 2) -> f5c40
        #   3. dress s_hit_data -> f5ce0(.., 0): replaces
        #   4. base s_dynamics_data units (source 1, name-skipped ones not created) -> f5c40: replaces
        #   5. base s_hit_data -> f5ce0(.., 1): only free slots (f4480 runs it when the dress header byte c < 0; all 672 dress
        #      dynamics archives have c = -1, archead/arcade_hair.md 1)
        #   6. default_ground (id 31) when slot 31 is still empty (f4480 tail, +0x358)
        # "slot": true on the record the character's table holds at the end; ArcSwing loads only those (-arcswingslots 0: all)
        slot = {}
        for c in unit_cols + cols_b[2] + dress_hits + cols_b[1]: slot[c["id"]] = c
        for c in base_hits: slot.setdefault(c["id"], c)
        if 31 not in slot:   # CharacterHitGround "default_ground", id 31 (ll3.exe 853a30)
            cols.append(dict(name="default_ground", id=31, priority=0, code=-1, **{"class": "Ground"}, shape="plane",
                             bones=[], offsets=[], radii=[], flags=dict(implicit=True), source="ll3.exe",
                             params=dict(height=0.05)))   # f4480 tail: CharacterHitGround +0x48 = *(0x853a48) -> float 0x853a28 = 0.05 m
            slot[31] = cols[-1]
        for c in cols: c["slot"] = slot.get(c["id"]) is c
        byid = {}
        for c in cols: byid.setdefault(c["id"], []).append(c["name"])
        bad = []; deadall = set()
        # A mask byte for an id no file fills is inert in the arcade: f6e40 tests slot `id` only when the character's
        # collider table holds a pointer there (param_1 + 0x168 + 16 id != 0), and the table is filled only by f5c40 (from
        # s_hit_data, GenHit / ManualHit units and the default ground). Such ids are "dead_ids" and get no collider name
        # (they were "?idN" before; 63 outfits, none of those ids exists in any BLBN of the series or base pack, accessory.pac
        # included). Ids filled only by units this exporter does not export as colliders (other_ids) stay "?idN" / unresolved.
        NM = lambda i: byid[i] if i in byid else (["?id%d" % i] if i in other else [])
        own = {id(x) for x in links}   # the file totals (dead_ids, unresolved) stay over the outfit's own units
        for l in links + links_b:
            l["colliders"] = [n for i in sorted(l["ids"]) for n in NM(i)]
            l["unresolved"] = [i for i in sorted(l["ids"]) if i not in byid and i in other]
            l["dead_ids"] = [i for i in sorted(l["ids"]) if i not in byid and i not in other]
            # per-bone bytes (bone record P+0xc0+id): 1 = on for that bone, 255 = off, 0 = as the unit (verified on data
            # patterns only, not in the exe)
            on = sorted({i for d in l["bone_masks"].values() for i, v in d.items() if v == 1} - set(l["ids"]))
            l["ids"] = {str(k): v for k, v in l["ids"].items()}
            l["bone_enable"] = [n for i in on for n in NM(i)]
            l["bone_overrides"] = {k: {NM(i)[0]: ("on" if v == 1 else "off" if v == 255 else v)
                                       for i, v in d.items() if NM(i)} for k, d in l["bone_masks"].items()}
            ub = sorted({i for d in l["bone_masks"].values() for i in d if i not in byid})
            if ub:
                l["unresolved"] = l["unresolved"] + ["bone:%d" % i for i in ub if i in other]
                l["dead_ids"] = l["dead_ids"] + ["bone:%d" % i for i in ub if i not in other]
            mi = sorted({i for d in l["merged_masks"].values() for i in d if i not in byid} - set(int(k) for k in l["ids"])
                        - set(ub))   # ids only the strand layer names (strand_masks; eb880 merges them in)
            l["unresolved"] = l["unresolved"] + ["strand:%d" % i for i in mi if i in other]
            l["dead_ids"] = l["dead_ids"] + ["strand:%d" % i for i in mi if i not in other]
            if id(l) in own: deadall |= {int(str(x).split(":")[-1]) for x in l["dead_ids"]}
            l["bone_masks"] = {k: {str(i): v for i, v in d.items()} for k, d in l["bone_masks"].items()}
            # per bone, the colliders the arcade particle really tests (eb880 merged bytes != 0)
            l["merged_colliders"] = {k: [n for i in sorted(d) for n in NM(i)] for k, d in l["merged_masks"].items()}
            l["merged_masks"] = {k: {str(i): v for i, v in d.items()} for k, d in l["merged_masks"].items()}
            if l["unresolved"] and id(l) in own: bad.append("%s ids %s" % (l["unit"], l["unresolved"]))
        nodes = arch_nodes(os.path.join(out, fo, "%s.arch" % fo))
        missing = sorted({x for c in cols if not c["source"].startswith("base:") for x in c["bones"]
                          if x and nodes is not None and x not in nodes})
        errs = [c["name"] for c in cols if c["shape"] == "error"]
        dup = sorted(i for i, v in byid.items() if len(v) > 1)
        dbase = {k: v for k, v in dict(limits_base=lim_b).items() if v}
        json.dump(dict(colliders=cols, links=links + links_b, limits=lim, missing_bones=missing, duplicate_ids=dup, dead_ids=sorted(deadall),
                       other_ids={str(i): v for i, v in sorted(other.items())}, **dbase),
                  open(os.path.join(out, fo, "coll.json"), "w"), indent=0)
        nd = sum(1 for c in cols if c["flags"].get("not_decoded"))
        # A pack with no collision_data is fine when no unit names a collider id: ll3.exe f4480 loads s_dynamics_data (f5670)
        # either way and only skips f5ce0 when the pack has no s_hit_data (You c105_d102, OUTFITS.md)
        # an .arch that is missing or unreadable leaves the bone check undone: that is CHECK, not OK
        ok = not errs and not missing and nodes is not None and (coll_files or not any(l["ids"] != {} for l in links))
        total["unresolved"] += bool(bad); total["dead"] = total.get("dead", 0) + bool(deadall); total["colliders"] += len(cols); total["not_decoded"] += nd
        total["partly"] += sum(1 for c in cols if c["flags"].get("partly_decoded"))
        for c in cols: total["classes"][c["class"]] = total["classes"].get(c["class"], 0) + 1
        total["ok" if ok else "fail"] += 1
        if not coll_files: total["nocoll"] += 1
        print(fo, "OK" if ok else "CHECK", "%d colliders (%d base, %d not decoded)" % (
              len(cols), sum(1 for c in cols if c["source"].startswith("base:")), nd),
              "%d units linked" % sum(1 for l in links if l["ids"]),
              ("errors %s" % errs) if errs else "", ("unresolved %s" % bad) if bad else "", ("dead ids %s" % sorted(deadall)) if deadall else "",
              ("missing bones %s" % missing) if missing else "", "" if nodes is not None else "no .arch",
              ("dup ids %s" % dup) if dup else "", "" if coll_files else "no collision_data (no unit names a collider)" if ok else "no collision_data")
    print("TOTAL", total)


if __name__ == "__main__":
    main()
