"""Arcade hand props (fans, towels, whistle, card, mic) of one song -> props_<music>.txt + one .arch per member and prop, for the
SIFAS MV player's arcade dance (ArcProps.cs). Args: <music 4-digit> <out dir> <arcade char ids, comma> [SIFAS member ids, comma;
default = arcade id, +90 for Aqours c11-c19]. Run: bash tools/arcade/batch/drun.sh /t/arc_props.py 0100 /o/out 9,3,5,1,2,4,6,8,7

What the arcade does (ll3.exe, traced statically with capstone): each member's live acb (motion.pac, "mot_NN_<name>_live_
<song>_...") holds an ACGP command track (exe walk 0x1402f6a00: entries u16 frame, u16 count, then u16 type, u16 size incl. the
4-byte head, body; a command runs once the dance clock in frames reaches its frame). The accessory handler (vtable 0x14072aab8,
jump table 0x1400c73ac) takes 24-29:
  24 attach   (0x1400c7135): u32 slot, u16 accessory id, u16 node id, 3f position, 3f rotation (deg), i32 motion id, u8 flags.
              0x1400c63d0 loads acc_<id> of the member's accessory.pac (its mdl; nothing at all when the slot already holds that id),
              0x1400c66e0 parents it to the body node with that id (BMD id table, 0x1400d4030: 2001 Bip001_RightHand, 2002
              Bip001_LeftHand, 2010 Bip001_RightHandMiddle3) at the local position / rotation (0x140345a00: Rz Ry Rx, as the
              skeleton's own Euler), scale 1; motion id >= 0: 0x1400c68f0 binds the acc entry's mot record with that id (= the song
              number) to the prop, on the dance clock.
  25 detach   (0x1400c71d7): u32 slot, releases model, motion and trail (0x1400c6f00).
  26 trail    (0x1400c7201): creates the swing trail effect on the prop (0x1400c6b50) with two prop edge nodes (0x1400c6ca0).
  27 trail on/off (0x1400c7278), 28 trail edge nodes (0x1400c7247), 29 re-attach to another node (0x1400c7329: u16 node,
              3f position, 3f rotation; the hand switch).
26-28 (the gold fan trails): "trail" lines (the commands) + "trailfile" (export_trail: the edge nodes' and the prop root's
world pose per dance frame, ARTR) + "trailtex" (trace_%03d.png), drawn by ArcPropsTrail.cs.
An acc entry with a "dyn" record (id 0; the 0540 mic's fur): 0x1400c66e0 hands it to f49e0 -> f5bb0 -> f5670, the outfits'
physics unit builder, so it is written as <key>/phys.json (phys_export.units) and ArcProps.cs hooks the prop into ArcSwing.

Space: Unity = hd_export.py's convention (M = arcade Z-up -> Unity, R' = M R M^T, t' = M t), the HD outfit skeleton's. For
members without an HD outfit the player puts the prop on the SIFAS hand through a frame match: each attach node gets its
node-local direction to its first child bone ("child"), from its parent ("par") and the palm side (hand Pinky1 - Index1, "side"),
arcade bind pose, Unity convention.

props_<music>.txt (text, one record per line, '#' comments):
  prop <key> <file.arch>                     key = cNN_accNNN_<motion or "bind">
  node <sifas id> <arcade node> <child arcade node or -> cx cy cz px py pz sx sy sz
  span <sifas id> <slot> <from frame> <to frame> <key> <arcade node> x y z qx qy qz qw   (to exclusive; local pose, scale 1)
  trail <sifas id> <slot> <frame> <cmd> <hex body>   (the command bodies, ArcPropsTrail.cs replays them)
  trailfile <sifas id> <slot> <file.bin>     trailtex <n> <trace_NNN.png>
.arch: hd_export's layout v1/v3 (nodes, textures, meshes, frames/fps/anim, v3 scale) with its face block empty (-1, 0, 0, -1, -1);
the prop's motion sampled per frame on the dance clock (frames from 0), only for nodes whose pose changes.
"""
import json
import os
import re
import shutil
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", ".."))
os.environ["HD_SONG"] = "-"          # hd_export: outfit-only import (no face inputs needed)
sys.path[:0] = ["/tools", os.path.join(ROOT, "notes/arcade_test/hd_chars/scripts"), os.path.join(ROOT, "notes/arcade_test/dance_camera")]
import numpy as np  # noqa: E402

import hd_export as H  # noqa: E402  (M, mat2quat, q_to_unity, wstr; same conversions as the HD outfits)
import phys_export  # noqa: E402  (units(): the outfits' phys.json units)
import export_arc as E  # noqa: E402
from arc_sample import sample_track  # noqa: E402  (the exe sampler of arc_dance.py: slerp for the dance rotation tracks)
from arcade_export import read_mesh  # noqa: E402
from bmar_dump import local_matrix, parse, parse_motion  # noqa: E402
from pac_list import parse_arc, unpack_cmp  # noqa: E402
from tex2png import decode  # noqa: E402
from install_song import owned_props  # noqa: E402  (the file set of a props_<music>.txt, as the install reads it)

M = H.M
NODE_IDS = {}   # filled per member from the BMD id table


def arc(b):
    if b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    if b[:4] == b"BMAR":
        b = b[8:]
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}


def arc_ids(b):
    """ARC records -> {(type, u16 id at record +4): bytes}: how the exe finds acc_<id> / its mot by id (0x1402de4c0)."""
    if b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    if b[:4] == b"BMAR":
        b = b[8:]
    count = struct.unpack_from("<H", b, 6)[0]
    pos = (0x30 + 4 * count + 0x1F) & ~0x1F
    ids = []
    for _ in range(count):
        ids.append((b[pos:pos + 4].rstrip(b"\0").decode(), struct.unpack_from("<H", b, pos + 4)[0]))
        nl = struct.unpack_from("<H", b, pos + 0x0E)[0]
        pos = (pos + 0x14 + max(nl, 1) + 0x1F) & ~0x1F
    L = parse_arc(b)
    assert len(L) == len(ids)
    return {ids[i]: (n, b[o:o + s]) for i, (t, n, o, s, h) in enumerate(L)}


def acgp(b):
    assert b[:4] == b"ACGP"
    out = []
    for ti in range(struct.unpack_from("<I", b, 8)[0]):
        a = struct.unpack_from("<I", b, 0xc + 4 * ti)[0]
        assert b[a:a + 4] == b"ACMD"
        for k in range(struct.unpack_from("<I", b, a + 8)[0]):
            p = a + struct.unpack_from("<I", b, a + 0xc + 4 * k)[0]
            fr, nc = struct.unpack_from("<HH", b, p)
            q = p + 4
            for _ in range(nc):
                ty, sz = struct.unpack_from("<HH", b, q)
                out.append((fr, ty & 0x7fff, b[q + 4:q + sz]))
                q += sz
    return sorted(out, key=lambda x: x[0])   # stable: same-frame commands keep their order


def body_ids(top):
    """BMD id table of the body model (model.pac): node id -> node name (0x1400d4030 looks the id up there)."""
    mp = arc(top["model.pac"][1])
    m = next(iter(mp.values()))[1]
    return mdl_ids(m), m


def mdl_ids(m):
    """BMD id table of a model: node id -> node name (the body's attach nodes; a prop's trail edge nodes, 0x1402f2d70)."""
    parts = {t: m[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(m[8:])}
    P, D = parts["BML"], parts["BMD"]
    cs = lambda o: P[o:P.index(b"\0", o)].decode()   # noqa: E731
    nodes = [cs(struct.unpack_from("<Q", body, 0)[0]) for tag, body in E.B.chunks(P) if tag == "NODE"]
    out, k = {}, struct.unpack_from("<I", D, 0x20)[0]
    while True:
        i, n, o = struct.unpack_from("<HHI", D, k)
        if i < 1000 or i > 9999:
            break
        idx = struct.unpack_from("<%dH" % n, D, o)
        out[i] = nodes[idx[0]]
        k += 8
    return out


def rot_u(rdeg):
    R = np.array(local_matrix({"t": (0, 0, 0), "r": tuple(np.radians(rdeg)), "s": (1, 1, 1)}), float)[:3, :3]
    return H.mat2quat(M @ R @ M.T)


def qmat(q):
    """(n, 4) quaternions (x, y, z, w) -> (n, 3, 3), bmar_dump.quat_matrix vectorised."""
    x, y, z, w = q.T
    return np.stack([np.stack([1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)], -1),
                     np.stack([2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)], -1),
                     np.stack([2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)], -1)], 1)


def local_frames(nd, tr, frames):
    """(n, 4, 4) local matrices of a node at these motion frames: its tracks (0 position, 3 rotation, 2 scale) where keyed,
    else its bind (bmar_dump.local_matrix; T R S)."""
    n = len(frames)
    L = np.tile(np.array(local_matrix({"t": nd["t"], "r": nd["r"], "s": nd.get("s", (1, 1, 1))}), float), (n, 1, 1))
    if not tr:
        return L
    top = int(frames.max()) + 1
    pick = lambda k, q: sample_track(tr[k], top, q, slerp=q)[frames]   # noqa: E731
    R = qmat(pick(3, True)) if 3 in tr else L[:, :3, :3] / np.linalg.norm(L[:, :3, :3], axis=1, keepdims=True)
    S = pick(2, False) if 2 in tr else np.linalg.norm(L[:, :3, :3], axis=1)
    if 0 in tr:
        L[:, :3, 3] = pick(0, False)
    L[:, :3, :3] = R * S[:, None, :]
    return L


def parents(names_pnames):
    """parent index per node: the nearest earlier node of that name (hd_export.py)"""
    last, par = {}, []
    for i, (n, p) in enumerate(names_pnames):
        par.append(last.get(p, -1))
        last[n] = i
    return par


def body_world(body_mdl, dmot, node, frames):
    """(n, 4, 4) arcade world matrix of a body node at these dance frames (the member's live mot on its bind skeleton)."""
    an = E.arc_nodes(body_mdl)
    par = parents([(a["name"], a["pname"]) for a in an])
    i = next(k for k, a in enumerate(an) if a["name"] == node)
    chain = []
    while i >= 0:
        chain.append(i)
        i = par[i]
    W = np.tile(np.eye(4), (len(frames), 1, 1))
    for i in reversed(chain):
        W = W @ local_frames(an[i], dmot["tracks"].get(an[i]["name"]), frames)
    return W


def prop_world(b_mdl, mot, frames):
    """(n, nodes, 4, 4) prop node matrices in the prop's model space at these dance frames (its motion clamped as in
    ArcProps.Pose; the bind pose without one)."""
    model = parse(b_mdl)
    an = E.arc_nodes(b_mdl)
    par = parents([(a["name"], a["pname"]) for a in an])
    nodes = model["nodes"]
    if mot is not None:
        nfr = int(round(mot["frames"]))
        mf = np.clip(np.round(frames / 60.0 * mot["fps"]).astype(int), 0, nfr - 1)
    W = []
    for i, nd in enumerate(nodes):
        L = local_frames(nd, mot["tracks"].get(nd["name"]) if mot is not None else None, mf if mot is not None else frames * 0)
        W.append(L if par[i] < 0 else W[par[i]] @ L)
    return np.stack(W, 1), [n["name"] for n in nodes]


def export_trail(out, cc, music, slot, body_mdl, dmot, spans, src, node_ids, f0, f1):
    """the trail edge nodes' world positions and the prop root's world frame, every dance frame f0..f1-1, Unity space (M),
    arcade units -> <cc>_trail<slot>_<music>.bin (ARTR v1). The player rebuilds the exe's trail ring for any frame from these:
    for frame F the strip is the samples of frames F-k..F in the root frame of F, on our prop root."""
    frames = np.arange(f0, f1)
    root = np.zeros((len(frames), 4, 4))
    pts = np.zeros((len(frames), len(node_ids), 3))
    got = np.zeros(len(frames), bool)
    for s_slot, s0, s1, key, node, p_u, q_u, p_a, r_deg in spans:
        if s_slot != slot:
            continue
        sel = (frames >= s0) & (frames < s1)
        if not sel.any():
            continue
        fr = frames[sel]
        Hw = body_world(body_mdl, dmot, node, np.minimum(fr, int(round(dmot["frames"])) - 1))
        Sl = np.array(local_matrix({"t": p_a, "r": tuple(np.radians(r_deg)), "s": (1, 1, 1)}), float)
        Rw = Hw @ Sl
        b_mdl, mot = src[key]
        PW, names = prop_world(b_mdl, mot, fr)
        root[sel] = Rw
        for k, nid in enumerate(node_ids):
            j = names.index(nid[1])
            pts[sel, k] = (Rw @ PW[:, j])[:, :3, 3]
        got[sel] = True
    if not got.all():
        raise RuntimeError(f"{cc} slot {slot}: no prop on frames {frames[~got][:5]}... of the trail range")
    M4 = np.eye(4)
    M4[:3, :3] = M
    RU = M4 @ root @ M4.T                     # R' = M R M^T, t' = M t
    PU = pts @ M.T
    fn = f"{cc}_trail{slot}_{music}.bin"
    with open(os.path.join(out, fn), "wb") as f:
        f.write(b"ARTR")
        f.write(struct.pack("<iiiii", 1, slot, f0, len(frames), len(node_ids)))
        for nid, name in node_ids:
            f.write(struct.pack("<i", nid))
            H.wstr(f, name)
        f.write(RU[:, :3, :].astype("<f4").tobytes())          # n x 3 x 4: rows of the root's world matrix
        f.write(PU.astype("<f4").tobytes())                    # n x nodes x 3
    step = np.linalg.norm(np.diff(pts, axis=0), axis=2)
    print(f"  trail slot {slot}: {fn}, frames {f0}..{f1 - 1}, nodes {[n for _, n in node_ids]}, "
          f"edge step per frame median {np.median(step) * 1000:.1f} mm, max {step.max() * 1000:.0f} mm")
    return fn


def frame_lines(sid, body_mdl, node):
    """node-local child / parent / palm-side directions (Unity convention, arcade bind pose) of an attach node."""
    an = E.arc_nodes(body_mdl)
    idx = {a["name"]: i for i, a in enumerate(an)}
    loc = {a["name"]: np.array(local_matrix({"t": a["t"], "r": a["r"], "s": (1, 1, 1)}), float) for a in an}

    def world(n):
        W = np.eye(4)
        while n in idx and an[idx[n]]["pname"] and n != "bml_axisNode":
            W = loc[n] @ W
            n = an[idx[n]]["pname"]
        return W
    side = "Left" if "Left" in node else "Right"
    child = f"Bip001_{side}HandMiddle1" if node.endswith("Hand") else \
        next((a["name"] for a in an if a["pname"] == node and a["name"].startswith("Bip001_")), None)
    Wn = world(node)
    c = M @ loc[child][:3, 3] if child else np.zeros(3)
    p = M @ (loc[node][:3, :3].T @ loc[node][:3, 3])   # parent -> node, in the node's frame
    s = M @ (Wn[:3, :3].T @ (world(f"Bip001_{side}HandPinky1")[:3, 3] - world(f"Bip001_{side}HandIndex1")[:3, 3]))
    f = lambda v: " ".join("%.6f" % x for x in v / max(np.linalg.norm(v), 1e-9))
    return f"node {sid} {node} {child or '-'} {f(c) if child else '0 0 0'} {f(p)} {f(s)}"


def export_prop(out, cc, acc, mdl_name, b_mdl, mot, key):
    """one prop model (+ its motion on the dance clock) -> <key>.arch, textures <cc>_<name>.png."""
    model = parse(b_mdl)
    an = E.arc_nodes(b_mdl)
    names = [n["name"] for n in model["nodes"]]
    assert names == [a["name"] for a in an]
    last, par = {}, []
    for i, a in enumerate(an):   # parent = nearest earlier node of that name (hd_export.py)
        par.append(last.get(a["pname"], -1))
        last[a["name"]] = i
    local = [np.array(local_matrix(n), float) for n in model["nodes"]]
    world = []
    for i in range(len(names)):
        world.append(local[i] if par[i] < 0 else world[par[i]] @ local[i])

    def ulocal(i):
        L = local[i]
        S = np.linalg.norm(L[:3, :3], axis=0)
        return M @ L[:3, 3], H.mat2quat(M @ (L[:3, :3] / S) @ M.T), S[[0, 2, 1]]
    btx = {}
    for t, n, p in E.walk(acc):
        if p[:4] == b"btx\0":
            btx.setdefault(re.sub(r"\.(btx|tga)$", "", n), p)
    tex_names, tex_idx = [], {}

    def tex(name):
        name = re.sub(r"\.tga$", "", name)
        if name not in tex_idx:
            if name not in btx:
                print("  no texture", name)
                return -1
            png = f"{cc}_{name}.png"
            decode(btx[name]).save(os.path.join(out, png))
            tex_idx[name] = len(tex_names)
            tex_names.append(png)
        return tex_idx[name]
    pal = [(node, np.array(inv)) for node, inv in model["palette"]]
    dev = max([float(np.abs(world[n] @ inv - np.eye(4)).max()) for n, inv in pal] or [0.0])
    meshes = []
    for node, mesh_i, mat_i in model["draws"]:
        m = model["meshes"][mesh_i]
        _mname, tname = model["materials"][mat_i]
        d = read_mesh(m)
        pos, nrm = d["pos"] @ M.T, d["nrm"] @ M.T
        uv = d["uv"].copy()
        uv[:, 1] = 1 - uv[:, 1]
        tris = d["tris"].copy()
        a, b_, c = pos[tris[:, 0]], pos[tris[:, 1]], pos[tris[:, 2]]
        if (np.cross(b_ - a, c - a) * (nrm[tris[:, 0]] + nrm[tris[:, 1]] + nrm[tris[:, 2]])).sum() < 0:
            tris = tris[:, ::-1]
        rec = dict(name=m["name"], col=tex(tname), pos=pos, nrm=nrm, uv=uv, tris=tris)
        if "skin" in d:
            j, w = d["skin"]
            order = np.argsort(-w, axis=1)[:, :4]
            w4, j4 = np.take_along_axis(w, order, 1), np.take_along_axis(j, order, 1)
            w4 = w4 / np.maximum(w4.sum(1, keepdims=True), 1e-9)
            used = sorted(set(j4[w4 > 0].tolist()))
            slot = {p: k for k, p in enumerate(used)}
            j4 = np.vectorize(lambda p: slot.get(p, 0))(j4)
            M4 = np.eye(4)
            M4[:3, :3] = M
            rec.update(node=-1, bones=[pal[p][0] for p in used], j=j4, w=w4, bp=[M4 @ pal[p][1] @ M4.T for p in used])
        else:
            rec.update(node=node)
        meshes.append(rec)
    # motion: sampled per dance frame; only nodes whose pose changes are animated, the rest take the motion's (constant) value
    nfr, fps, anim, scl = 0, 60.0, [], []
    base = [ulocal(i) for i in range(len(names))]
    if mot is not None:
        nfr, fps = int(round(mot["frames"])), float(mot["fps"])
        for i, n in enumerate(names):
            tr = mot["tracks"].get(n)
            if not tr:
                continue
            t0, q0, s0 = base[i]
            q = H.q_to_unity(sample_track(tr[3], nfr, True, slerp=True)) if 3 in tr else np.tile(q0, (nfr, 1))
            q *= np.where(q[:, 3:4] < 0, -1, 1)
            p = sample_track(tr[0], nfr, False) @ M.T if 0 in tr else np.tile(t0, (nfr, 1))
            s = sample_track(tr[2], nfr, False)[:, [0, 2, 1]] if 2 in tr else np.tile(s0, (nfr, 1))
            moves = [np.abs(q - q[0]).max() > 1e-5, np.abs(p - p[0]).max() > 1e-6, np.abs(s - s[0]).max() > 1e-5]
            base[i] = (p[0], q[0], s[0])
            if any(moves):
                if moves[2]:
                    scl.append((len(anim), s))
                anim.append((i, q, p if moves[1] else None))
    fname = os.path.join(out, key + ".arch")
    with open(fname, "wb") as f:
        f.write(b"ARCH")
        f.write(struct.pack("<i", 3 if scl else 1))
        f.write(struct.pack("<i", len(names)))
        for i, n in enumerate(names):
            t, q, s = base[i]
            H.wstr(f, n)
            f.write(struct.pack("<i", par[i]))
            f.write(struct.pack("<3f4f3f", *t, *q, *s))
        f.write(struct.pack("<i", len(tex_names)))
        for t in tex_names:
            H.wstr(f, t)
        f.write(struct.pack("<i", len(meshes)))
        for r in meshes:
            H.wstr(f, r["name"])
            f.write(struct.pack("<5i", r["col"], -1, r["node"], len(r["pos"]), r["tris"].size))
            if scl:
                f.write(struct.pack("<i", 0))   # v2+: part
            for k in ("pos", "nrm", "uv"):
                f.write(r[k].astype("<f4").tobytes())
            f.write(r["tris"].astype("<i4").tobytes())
            if scl:
                f.write(struct.pack("<i", 0))   # v2+: no shapes
            if r["node"] < 0:
                f.write(struct.pack("<i", len(r["bones"])))
                f.write(np.array(r["bones"], "<i4").tobytes())
                f.write(np.array(r["bp"], "<f4").tobytes())
                f.write(r["j"].astype("<i4").tobytes())
                f.write(r["w"].astype("<f4").tobytes())
        f.write(struct.pack("<ifi", nfr, fps, len(anim)))
        for n, q, p in anim:
            f.write(struct.pack("<iB", n, p is not None))
        if anim:
            f.write(np.round(np.clip(np.stack([q for _, q, _ in anim], 1), -1, 1) * 32767).astype("<i2").tobytes())
        P = [p for _, _, p in anim if p is not None]
        if P:
            f.write(np.stack(P, 1).astype("<f4").tobytes())
        if scl:
            f.write(struct.pack("<i", len(scl)))
            f.write(np.array([a for a, _ in scl], "<i4").tobytes())
            f.write(np.stack([s for _, s in scl], 1).astype("<f4").tobytes())
            f.write(struct.pack("<iiiii", -1, 0, 0, -1, -1))   # v2+ face block: none
    print(f"  {key}.arch: {mdl_name}, {len(names)} nodes, {len(meshes)} meshes ({sum(len(r['pos']) for r in meshes)} vtx), "
          f"textures {tex_names}, motion {nfr} frames x {len(anim)} nodes ({len(P)} pos, {len(scl)} scale), "
          f"inverse-bind vs bind world max {dev:.2e}")


def trail_lines(out, cc, sid, music, slot, cl, spans, src, body_mdl, texs):
    """one slot's trail commands -> the ARTR file (export_trail), the trace textures it names (trace_%03d of
    common.pac.arcade's common_tex.pac, 0x1400c6df0), "trailfile" / "trailtex" lines."""
    made = [fr for fr, ty, _b in cl if ty == 26]
    if not made:
        print(f"  slot {slot}: trail commands without a create (26): left out")
        return []
    f0 = made[0]
    sp = [s for s in spans if s[0] == slot]
    key = next((s[3] for s in sp if s[1] <= f0 < s[2]), None)
    if key is None:
        print(f"  slot {slot}: trail created on f{f0} with no prop on the slot (0x1400c6b50 does nothing): left out")
        return []
    nid, tx = set(), set()
    for fr, ty, b in cl:
        if ty == 26:
            nid |= set(struct.unpack_from("<HH", b, 6)); tx.add(struct.unpack_from("<i", b, 12)[0])
        elif ty == 28:
            nid |= set(struct.unpack_from("<HH", b, 4)); tx.add(struct.unpack_from("<i", b, 8)[0])
    keys = {s[3] for s in sp}
    if len(keys) != 1:
        raise RuntimeError(f"{cc} slot {slot}: trail over {len(keys)} different props {keys}: one edge-node table assumed")
    ids = mdl_ids(src[key][0])
    if not nid <= set(ids):
        raise RuntimeError(f"{cc} slot {slot}: trail node ids {sorted(nid - set(ids))} not in {key}'s id table {ids}")
    node_ids = [(i, ids[i]) for i in sorted(nid)]
    dname, dpac = E.find(f"/g/live/{music}/{cc}_{music}.pac", "mot")
    dmot = parse_motion(dpac)
    if abs(dmot["fps"] - 60) > 1e-3 or (src[key][1] is not None and abs(src[key][1]["fps"] - 60) > 1e-3):
        raise RuntimeError(f"{cc}: dance / prop motion not at 60 fps: frames would need interpolating")
    f1 = min(max(s[2] for s in sp), int(round(dmot["frames"])))
    fn = export_trail(out, cc, music, slot, body_mdl, dmot, sp, src, node_ids, f0, f1)
    lines = [f"trailfile {sid} {slot} {fn}"]
    for n in sorted(tx):
        if n in texs:
            continue
        name = "trace_%03d" % n
        if "_common" not in texs:
            texs["_common"] = {nm: p for t, nm, p in E.walk(open("/g/common/common.pac.arcade", "rb").read()) if t == "tex" and nm.startswith("trace_")}
        p = texs["_common"].get(name)
        if p is None:
            print(f"  texture {name} not in common.pac.arcade: trail drawn without it")
            texs[n] = None
            continue
        decode(p).save(os.path.join(out, name + ".png"))
        texs[n] = name + ".png"
        lines.insert(0, f"trailtex {n} {name}.png")
    return lines


def main():
    music, out = sys.argv[1], sys.argv[2]
    arc_ids_ = [int(x) for x in sys.argv[3].split(",")]
    sif = [int(x) for x in sys.argv[4].split(",")] if len(sys.argv) > 4 else [a + 90 if a > 10 else a for a in arc_ids_]
    if len(sif) != len(arc_ids_):
        sys.exit("one SIFAS id per arcade id")
    os.makedirs(out, exist_ok=True)
    # an older run's props_<music>.txt and every file it names go first: a song that has no props now (or other ones) must not
    # keep them (install_song.py installs what props_<music>.txt names)
    for n in owned_props(out, music):
        p = os.path.join(out, n)
        if os.path.isdir(p):
            shutil.rmtree(p)
        elif os.path.exists(p):
            os.remove(p)
    lines = [f"# arcade hand props of {music} (arc_props.py); frames on the dance clock (60 fps)"]
    props, src, texs = {}, {}, {}
    for a, sid in zip(arc_ids_, sif):
        cc = "c%02d" % a
        top = arc(open(f"/g/chr/{cc}/{cc}.pac", "rb").read())
        acbs = [(n, b) for n, (t, b) in arc(top["motion.pac"][1]).items()
                if t == "acb" and (mm := re.search(r"_live_0*(\d+)_", n)) and int(mm.group(1)) == int(music)]
        if len(acbs) != 1:
            print(cc, "live acb:", [n for n, _ in acbs] or "none", "-> no props")
            continue
        acb_name, acb = acbs[0]
        cmds = [c for c in acgp(acb) if 24 <= c[1] <= 29]
        if not cmds:
            continue
        ids, body_mdl = body_ids(top)
        accs = arc_ids(top["accessory.pac"][1])
        print(cc, "->", sid, acb_name, len(cmds), "accessory commands")
        cur = {}        # slot -> open span [from, key, node, pos, quat]
        held = {}       # slot -> accessory id (0x1400c63d0: the same id again does nothing)
        spans, nodes_used, trails = [], set(), {}

        def close(slot, fr):
            s = cur.pop(slot, None)
            if s and fr > s[0]:
                spans.append((slot, s[0], fr) + tuple(s[1:]))
        for fr, ty, b in cmds:
            if ty == 24:
                slot, aid, nid = struct.unpack_from("<IHH", b, 0)
                pos, rot = struct.unpack_from("<3f", b, 8), struct.unpack_from("<3f", b, 20)
                mot_id, flag = struct.unpack_from("<iB", b, 32)
                if held.get(slot) == aid:
                    print(f"  f{fr} attach acc {aid} again: already held, nothing (as the exe)")
                    continue
                close(slot, fr)
                held[slot] = aid
                en = accs.get(("acc", aid))
                if en is None:
                    print(f"  f{fr} acc {aid} not in accessory.pac: left out")
                    continue
                inner = arc_ids(en[1])
                mdl = next(((n, x) for (t, _i), (n, x) in inner.items() if t == "mdl"), None)
                mot = inner.get(("mot", mot_id)) if mot_id >= 0 else None
                if mot_id >= 0 and mot is None:
                    print(f"  f{fr} acc {aid}: no mot record {mot_id}, bind pose")
                key = f"{cc}_acc{aid:03d}_" + (f"{mot_id:04d}" if mot is not None else "bind")
                if key not in props:
                    export_prop(out, cc, en[1], mdl[0], mdl[1], parse_motion(mot[1]) if mot else None, key)
                    props[key] = key + ".arch"
                    src[key] = (mdl[1], parse_motion(mot[1]) if mot else None)
                    dyn = inner.get(("dyn", 0))
                    if dyn is not None:   # 0x1400c66e0 -> f49e0 -> f5bb0 -> f5670: the outfits' unit builder (phys_export)
                        os.makedirs(os.path.join(out, key), exist_ok=True)
                        us = phys_export.units(dyn[1])
                        with open(os.path.join(out, key, "phys.json"), "w") as f:
                            json.dump({"units": us}, f, indent=0)
                        print(f"  {key}: dyn {dyn[0]} -> {key}/phys.json, units " + ", ".join(
                            "%s:%x (%d strands)" % (u["name"], u["type"], len(u["strands"])) for u in us))
                node = ids[nid]
                nodes_used.add(node)
                print(f"  f{fr} attach slot {slot} acc {aid} ({en[0]}) on {nid} = {node} pos {np.round(pos, 4)} rot {rot} motion "
                      f"{mot_id} ({mot[0] if mot else '-'}) flags {flag}")
                if flag & 2:
                    print("  WARNING: flag 2 (motion speed left unset by the exe): played at speed 1 here")
                cur[slot] = [fr, key, node, M @ np.array(pos), rot_u(rot), pos, rot]
            elif ty == 25:
                slot = struct.unpack_from("<I", b, 0)[0]
                print(f"  f{fr} detach slot {slot}")
                close(slot, fr)
                held.pop(slot, None)
            elif ty == 29:
                slot, nid = struct.unpack_from("<IH", b, 0)
                pos, rot = struct.unpack_from("<3f", b, 8), struct.unpack_from("<3f", b, 20)
                s = cur.get(slot)
                if s is None:
                    print(f"  f{fr} re-attach on an empty slot {slot}: nothing")
                    continue
                close(slot, fr)
                node = ids[nid]
                nodes_used.add(node)
                print(f"  f{fr} re-attach slot {slot} on {nid} = {node} pos {np.round(pos, 4)} rot {rot}")
                cur[slot] = [fr, s[1], node, M @ np.array(pos), rot_u(rot), pos, rot]
            else:
                lines.append(f"trail {sid} {struct.unpack_from('<I', b, 0)[0]} {fr} {ty} {b.hex()}")
                trails.setdefault(struct.unpack_from("<I", b, 0)[0], []).append((fr, ty, b))
        for slot in list(cur):
            close(slot, 65535)
        for node in sorted(nodes_used):
            lines.append(frame_lines(sid, body_mdl, node))
        for slot, cl in sorted(trails.items()):
            lines += trail_lines(out, cc, sid, music, slot, cl, spans, src, body_mdl, texs)
        for slot, f0, f1, key, node, p, q, *_ in spans:
            lines.append(f"span {sid} {slot} {f0} {f1} {key} {node} " + " ".join("%.6f" % x for x in list(p) + list(q)))
    lines[1:1] = [f"prop {k} {v}" for k, v in props.items()]
    if not props:
        print("no props in", music)
        return
    with open(os.path.join(out, f"props_{music}.txt"), "w") as f:
        f.write("\n".join(lines) + "\n")
    print("wrote", os.path.join(out, f"props_{music}.txt"), len(props), "props,", sum(1 for x in lines if x.startswith("span")), "spans")


if __name__ == "__main__":
    main()
