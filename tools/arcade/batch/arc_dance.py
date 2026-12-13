"""BATCH version of notes/arcade_test/dance_camera/export_arc.py (any song). Args: <music 4-digit> <out dir> <arcade char ids, comma> [SIFAS member ids, comma; default = arcade id, +90 for Aqours c11-c19]
Arcade (SIFAC ll3) dance + camera -> compact files for the SIFAS MV player (-arcdance / -arccam).
Run: bash run.sh export_arc.py [member numbers]   (python:3.12-slim + numpy; /g arcade root, /tools ll3 tools, /w this folder).
Dance  out/cNN.arcd: per frame (60 fps, arcade dance clock) the WORLD rotation delta from bind D(t) = R(t) R_bind^-1 of each
       mapped arcade bone and the Bip001_Hips world position, both in Unity space (bml_axisNode Z-up->Y-up, then X mirror).
       The player retargets: bone.rotation = D(t) * FromTo(sifasRestDir, arcBindDir) * sifasRestRotation.
Camera out/0020.arcc: BSCM position / rotation / fov per frame, converted the same way (camera looks along local -Z);
v2 appends the arcade's cut marks (int count + frame list, last frame of each shot).
Camera_Interest out/0020.arci: the camera .bmarc's interest node per camera frame (record 112 interest DOF, export_interest)."""
import sys, struct, math, json, os
sys.path.insert(0, "/tools"); sys.path.insert(0, "/deps")
import numpy as np
import bmar_dump as B
from pac_list import parse_arc, unpack_cmp

SONG = sys.argv[1]
OUT = sys.argv[2]
ARC_IDS = [int(x) for x in sys.argv[3].split(",")]
SIF_IDS = [int(x) for x in sys.argv[4].split(",")] if len(sys.argv) > 4 else [a + 90 if a > 10 else a for a in ARC_IDS]
if len(SIF_IDS) != len(ARC_IDS): sys.exit(f"{len(ARC_IDS)} arcade ids but {len(SIF_IDS)} SIFAS ids: one SIFAS id per arcade girl")
SONGPAC = f"/g/live/{SONG}/{SONG}.pac.arcade" if os.path.exists(f"/g/live/{SONG}/{SONG}.pac.arcade") else f"/g/live/{SONG}/{SONG}.pac"


def walk(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try:
        L = parse_arc(b)
    except AssertionError:
        return
    for tag, name, off, size, h in L:
        p = b[off:off + size]
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        yield tag, name, p
        yield from walk(p)


def find(path, tag):
    for t, n, p in walk(open(path, "rb").read()):
        if t == tag: return n, p


# ---------- quaternion helpers (x, y, z, w), vectorised over leading axes ----------
def qmul(a, b):
    x1, y1, z1, w1 = np.moveaxis(a, -1, 0); x2, y2, z2, w2 = np.moveaxis(b, -1, 0)
    return np.stack([w1 * x2 + x1 * w2 + y1 * z2 - z1 * y2, w1 * y2 - x1 * z2 + y1 * w2 + z1 * x2,
                     w1 * z2 + x1 * y2 - y1 * x2 + z1 * w2, w1 * w2 - x1 * x2 - y1 * y2 - z1 * z2], -1)


def qconj(q): return q * np.array([-1, -1, -1, 1.0])


def qrot(q, v):
    qv = np.concatenate([v, np.zeros(v.shape[:-1] + (1,))], -1)
    return qmul(qmul(q, qv), qconj(q))[..., :3]


def qmat(q):  # rotation matrix of (x, y, z, w), vectorised over leading axes
    x, y, z, w = np.moveaxis(q, -1, 0)
    return np.stack([np.stack([1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)], -1),
                     np.stack([2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)], -1),
                     np.stack([2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)], -1)], -2)


def qeuler(r):  # arcade bind Euler radians, R = Rz Ry Rx
    def ax(i, a):
        v = [0.0, 0.0, 0.0, math.cos(a / 2)]; v[i] = math.sin(a / 2); return np.array(v)
    return qmul(qmul(ax(2, r[2]), ax(1, r[1])), ax(0, r[0]))


from arc_sample import sample_track  # noqa: E402  (the exe sampler, one copy for every exporter)


def to_unity_q(q): return q * np.array([1.0, -1, -1, 1])   # X mirror of a rotation
def to_unity_p(p): return p * np.array([-1.0, 1, 1])


# (SIFAS bone, arcade source, SIFAS dir (from, to), arcade dir (from, to)); None = no alignment
def bone_map():
    L = []
    def add(s, a, sd, ad): L.append((s, a, sd, ad))
    add("Hips", "Bip001_Hips", None, None)
    add("Spine", "Bip001_Spine", ("Spine", "Spine1"), ("Bip001_Spine", "Bip001_Spine1"))
    add("Spine1", "Bip001_Spine1", ("Spine1", "Spine2"), ("Bip001_Spine1", "Bip001_Neck"))
    add("Spine2", "Bip001_Spine1", ("Spine2", "Neck"), ("Bip001_Spine1", "Bip001_Neck"))
    add("Neck", "Bip001_Neck", ("Neck", "Head"), ("Bip001_Neck", "Bip001_Head"))
    add("Head", "Bip001_Head", ("Head", "Head_End"), ("Bip001_Head", "Bip001_HeadNub"))
    for S, s in (("Left", "L"), ("Right", "R")):
        A = "Bip001_" + S
        add(S + "Shoulder", A + "Shoulder", (S + "Shoulder", S + "Arm"), (A + "Shoulder", A + "Arm"))
        add(S + "Arm", A + "Arm", (S + "Arm", S + "ForeArm"), (A + "Arm", A + "ForeArm"))
        add(S + "ArmRoll", "Bip001_kata%s_02" % s, (S + "Arm", S + "ForeArm"), (A + "Arm", A + "ForeArm"))
        add(S + "ForeArm", A + "ForeArm", (S + "ForeArm", S + "Hand"), (A + "ForeArm", A + "Hand"))
        add(S + "ForeArmRoll", "Bip001_arm%s_05" % s, (S + "ForeArm", S + "Hand"), (A + "ForeArm", A + "Hand"))
        add(S + "Hand", A + "Hand", (S + "Hand", S + "HandMiddle1"), (A + "Hand", A + "HandMiddle1"))
        for fg in ("Thumb", "Index", "Middle", "Ring", "Pinky"):
            for k in (1, 2, 3):
                n0, n1 = S + "Hand" + fg + str(k), S + "Hand" + fg + str(k + 1)
                add(n0, "Bip001_" + n0, (n0, n1), ("Bip001_" + n0, "Bip001_" + n1))
        add(S + "UpLeg", A + "UpLeg", (S + "UpLeg", S + "Leg"), (A + "UpLeg", A + "Leg"))
        add(S + "Leg", A + "Leg", (S + "Leg", S + "Foot"), (A + "Leg", A + "Foot"))
        toe = "Bip001_LeftToebase_" if S == "Left" else "Bip001_RightToeBase"
        add(S + "Foot", A + "Foot", (S + "Foot", S + "ToeBase"), (A + "Foot", toe))
        add(S + "ToeBase", toe, (S + "ToeBase", S + "ToeBase_End"), (toe, "Bip001_%s_Toe0Nub" % s))
    return L


def twist_helpers():
    """The arm twist helpers the arcade outfits skin the arms to (pure twists about their x on every dance), written per frame
    to the cNN.arct sidecar for ArcHd: kataX_01..03 under Arm, armX_04 / 05 under ForeArm, handX_06 under Hand."""
    return ["Bip001_%s%s_%s" % (b, s, k) for s in ("L", "R") for b, k in (("kata", "01"), ("kata", "02"), ("kata", "03"), ("arm", "04"), ("arm", "05"), ("hand", "06"))]


def q_hd(q):   # arcade quaternion -> the .arch's Unity axes (hd_export.q_to_unity: M v M^T, M = (-x, z, -y)), the outfit's local frames
    return np.stack([q[..., 0], -q[..., 2], q[..., 1], q[..., 3]], -1)


def wstr(f, s):
    b = s.encode("ascii"); f.write(struct.pack("<B", len(b))); f.write(b)


def arc_nodes(model):
    """NODE list with the parent taken from the name pointer at +0x08 (+0x60 is flags, notes/arcade_anim.md)."""
    parts = {t: model[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(model[8:])}
    P = parts["BML"]
    cs = lambda o: P[o:P.index(b"\0", o)].decode() if o else ""
    out = []
    for tag, body in B.chunks(P):
        if tag == "NODE":
            n, par = struct.unpack_from("<QQ", body, 0)
            out.append(dict(name=cs(n), pname=cs(par), t=struct.unpack_from("<3f", body, 0x10), r=struct.unpack_from("<3f", body, 0x28)))
    return out


def live_costume():
    """The song's own costume series from the arcade live table (viewer catalog, /cat; live id = music * 1000 + 1), or None.
    It is the first bind candidate tried (bind_model); the bind used is the first candidate whose rest matches the dance."""
    try:
        for s in json.load(open("/cat/catalog.json", encoding="utf-8"))["songs"]:
            if s.get("music") == int(SONG) and s.get("costumeSeries") is not None: return int(s["costumeSeries"])
    except (OSError, ValueError, KeyError):
        pass
    return None


COSTUME = live_costume()


BIND_TOL = 1e-3   # m: largest |dance offset - model rest offset| over the mapped bones for a model to be the dance's bind


def bind_model(cc, mot, report):
    """The skeleton the dance was made on. Every dance keys a constant translation on every mapped bone (the bone offsets it
    was authored with), so the bind is the first model whose NODE rest offsets equal those keys: the song costume, then the
    body model, then the girl's other costumes. A model that only differs from the dance's skeleton is not used, whatever it
    is: Hanayo's body model (c08.pac) is off from the dance and from all 39 of her costumes by up to 19.5 mm (Neck 14.8 mm,
    clavicle 8.4 mm, arm rest rotations, its own skin binds disagree with its NODE rest by up to 0.90), Ruby's HPT costume
    (d106) has its shoulder joints 17 mm off and a 16 mm longer upper arm than the dances (in the arcade the dance's keys
    override those offsets). Some dances key an offset no model has (0070: kataL_02 3.7 mm off on every model of every
    girl); then the first candidate within BIND_TOL of the closest one is used (reported as bind_mismatch).
    Returns (model name, NODE list, offset mismatch m)."""
    need = {x for _s, a, _sd, ad in bone_map() for x in [a] + (list(ad) if ad else [])}
    keyed = {}
    for nm in need:
        tr = mot["tracks"].get(nm, {})
        if 0 in tr:
            v = np.array([k[1] for k in tr[0]], float)
            if np.abs(v - v[0]).max() < 1e-4: keyed[nm] = v.mean(0)   # constant offset (not the hips' root motion)
    # constant rotation keys (bones the dance does not animate): only reported on bind_mismatch, not used to choose (A4-L6)
    keyedR = {}
    for nm in need:
        tr = mot["tracks"].get(nm, {})
        if 3 in tr:
            v = np.array([k[1] for k in tr[3]], float); v *= np.where((v @ v[0])[:, None] < 0, -1, 1)
            if np.abs(v - v[0]).max() < 1e-4: keyedR[nm] = v[0] / np.linalg.norm(v[0])
    def rot_err(by):   # deg: largest angle between a constant rotation key and the model's NODE rest rotation
        return max((float(np.degrees(2 * np.arccos(min(1.0, abs(float(np.dot(qeuler(by[nm]["r"]), q))))))) for nm, q in keyedR.items()), default=0.0)
    paths = [f"/g/chr/{cc}/d%03d/d%03d.pac" % (COSTUME, COSTUME)] if COSTUME is not None else []
    paths.append(f"/g/chr/{cc}/{cc}.pac")
    rest = sorted(os.path.join(f"/g/chr/{cc}", d, d + ".pac") for d in os.listdir(f"/g/chr/{cc}") if d.startswith("d"))
    cands = []; tried = []
    for path in paths + [p for p in rest if p not in paths]:
        if not os.path.exists(path): continue
        try:
            mname, model = find(path, "mdl"); nodes = arc_nodes(model)
        except Exception as e:
            tried.append(f"{path}: unreadable ({e})"); continue
        by = {nd["name"]: nd for nd in nodes}
        if not need <= set(by):   # must carry the whole skeleton the dance is retargeted from
            tried.append(f"{path}: {mname} lacks {sorted(need - set(by))[:4]}"); continue
        err = max((float(np.abs(np.array(by[nm]["t"]) - t).max()) for nm, t in keyed.items()), default=0.0)
        cands.append((mname, nodes, err, path, rot_err(by)))
        if err <= BIND_TOL: break
    if not cands:
        raise RuntimeError(f"{cc}: no model carries the dance's skeleton ({len(need)} mapped bones); tried: " + ("; ".join(tried) or "no model files"))
    low = min(c[2] for c in cands)
    best = next(c for c in cands if c[2] <= low + BIND_TOL)
    if best[2] > BIND_TOL:
        report.setdefault("bind_mismatch", {})[cc] = [best[0], round(best[2], 4)]
        report.setdefault("bind_mismatch_rot_deg", {})[cc] = round(best[4], 2)   # over the bones with constant rotation keys
        print(f"{cc}: bind mismatch {best[0]}: offset {best[2] * 1000:.1f} mm, rest rotation up to {best[4]:.2f} deg off ({len(keyedR)} constant rotation keys)", flush=True)
    if COSTUME is not None and best[3] != paths[0]:
        report.setdefault("bind_not_song_costume", {})[cc] = best[0]
    return best[:3]


def export_member(n, sid, report):
    cc = "c%02d" % n; oc = "c%02d" % sid
    dname, dpac = find(f"/g/live/{SONG}/{cc}_{SONG}.pac", "mot")
    mot = B.parse_motion(dpac)
    mname, nodes, bind_err = bind_model(cc, mot, report)
    idx = {nd["name"]: i for i, nd in enumerate(nodes)}
    for nd in nodes: nd["parent"] = idx.get(nd["pname"], -1)
    nfr = int(round(mot["frames"]))
    bm = bone_map()
    need = set()
    for s, a, sd, ad in bm:
        for x in [a] + (list(ad) if ad else []):
            i = idx.get(x)
            while i is not None and i >= 0 and i not in need:
                need.add(i); p = nodes[i]["parent"]; i = p if p is not None and p >= 0 and p != i else None
    # the twist helpers (cNN.arct): their parents (Arm / ForeArm / Hand) are mapped, so they add no other node
    twh = [idx[x] for x in twist_helpers() if x in idx and nodes[idx[x]]["parent"] in need]
    need.update(twh)
    hl = {}   # twist helper node -> its local rotation per frame (arcade space)
    wq, wp, bq, bp = {}, {}, {}, {}
    smax = 0.0
    # Scale tracks (the finger segments 1-3 of 22 of 27 dances: a curled finger's segment 1 z up to 1.10, segment 2 y / z down
    # to 0.75 / 0.91, segment 3 x up to 1.33). The arcade inherits the full matrix (world = parent world * T R S; its own bone
    # matrices carry inherited scale, arctrace BONE records), so segment 3 is skewed by segment 2's squash: the finger gets
    # thinner and its tip turns by up to 8 deg (19 on 0070). wl / wps: that scaled world (linear part, position) for the bones
    # with a scale on themselves or above; the per-frame local scale goes to the sidecar cNN.arcs (v1, below) for the player.
    wl, wps, lsd = {}, {}, {}
    def depth(i):
        d = 0
        while nodes[i]["parent"] >= 0: i = nodes[i]["parent"]; d += 1
        return d
    for i in sorted(need, key=depth):  # parents before children
        nd = nodes[i]; tr = mot["tracks"].get(nd["name"], {})
        rq = qeuler(nd["r"]); t0 = np.array(nd["t"], float)
        lq = sample_track(tr[3], nfr, True, slerp=True) if 3 in tr else np.tile(rq, (nfr, 1))
        lt = sample_track(tr[0], nfr, False) if 0 in tr else np.tile(t0, (nfr, 1))
        if 2 in tr: smax = max(smax, float(np.abs(np.array([k[1] for k in tr[2]]) - 1).max()))
        ls = sample_track(tr[2], nfr, False) if 2 in tr else None
        if ls is not None and np.abs(ls - 1).max() < 1e-4: ls = None
        if ls is not None: lsd[i] = ls
        if i in twh: hl[i] = lq
        p = nd["parent"]
        if p is None or p < 0 or p not in wq:
            wq[i], wp[i], bq[i], bp[i] = lq, lt, rq, t0
            if ls is not None: wl[i] = qmat(lq) * ls[:, None, :]; wps[i] = lt
        else:
            wq[i] = qmul(wq[p], lq); wp[i] = wp[p] + qrot(wq[p], lt)
            bq[i] = qmul(bq[p], rq); bp[i] = bp[p] + qrot(bq[p][None], t0[None])[0]
            if p in wl or ls is not None:
                Lp = wl[p] if p in wl else qmat(wq[p])
                wps[i] = (wps[p] if p in wps else wp[p]) + np.einsum("fij,fj->fi", Lp, lt)
                wl[i] = Lp @ qmat(lq) * (ls[:, None, :] if ls is not None else 1.0)
    hips = idx["Bip001_Hips"]
    hp = to_unity_p(wp[hips]); hbp = to_unity_p(bp[hips])
    def leg(S):
        u, l, f = (bp[idx["Bip001_%s%s" % (S, k)]] for k in ("UpLeg", "Leg", "Foot"))
        return np.linalg.norm(u - l) + np.linalg.norm(l - f)
    arcLeg = (leg("Left") + leg("Right")) / 2
    seg = lambda x, y: float(np.linalg.norm(bp[idx["Bip001_" + y]] - bp[idx["Bip001_" + x]]))
    arm_len = [seg(S + a, S + b) for S in ("Left", "Right") for a, b in (("Shoulder", "Arm"), ("Arm", "ForeArm"), ("ForeArm", "Hand"))]
    rows = []
    for s, a, sd, ad in bm:
        if a not in idx or (ad and (ad[0] not in idx or ad[1] not in idx)):
            report.setdefault("missing", []).append(f"{cc}:{a}"); continue
        Wq, Bq = to_unity_q(wq[idx[a]]), to_unity_q(bq[idx[a]])
        D = qmul(Wq, qconj(Bq)[None])
        D *= np.where(D[:, 3:4] < 0, -1, 1)
        dirv = np.zeros(3)
        if ad:
            dirv = to_unity_p(bp[idx[ad[1]]] - bp[idx[ad[0]]]); dirv /= np.linalg.norm(dirv)
        # v3: palm side (Index1 -> Pinky1 at bind) for the hand and its fingers, so the player also matches the twist
        # around the bone (direction alone leaves the roll of the SIFAS rest pose: fingers then curl sideways)
        side = np.zeros(3)
        if "Hand" in s:
            A = "Bip001_" + ("Left" if s.startswith("Left") else "Right")
            if A + "HandIndex1" in idx and A + "HandPinky1" in idx:
                side = to_unity_p(bp[idx[A + "HandPinky1"]] - bp[idx[A + "HandIndex1"]]); side /= np.linalg.norm(side)
        # v5: the bind length of that segment (arcade units), so the player can rebuild the arcade's own joint positions
        # (fingertips: D_parent * dir * len per segment = the arcade FK offset, exactly)
        blen = float(np.linalg.norm(bp[idx[ad[1]]] - bp[idx[ad[0]]])) if ad else 0.0
        rows.append((s, a, sd, dirv, D, side, blen))
    with open(f"{OUT}/{oc}.arcd", "wb") as f:
        fb = (to_unity_p(bp[idx["Bip001_LeftFoot"]])[1] + to_unity_p(bp[idx["Bip001_RightFoot"]])[1]) / 2
        f.write(b"ARCD"); f.write(struct.pack("<iiffff", 5, nfr, float(mot["fps"]), float(arcLeg), float(hbp[1]), float(fb)))
        # v4 (B1): arcade bind lengths clavicle (Shoulder->Arm), upper arm (Arm->ForeArm), forearm (ForeArm->Hand), L then R
        f.write(struct.pack("<6f", *arm_len))
        f.write(struct.pack("<i", len(rows)))
        for s, a, sd, dirv, D, side, blen in rows:
            wstr(f, s); wstr(f, a); wstr(f, sd[0] if sd else ""); wstr(f, sd[1] if sd else "")
            f.write(struct.pack("<3f", *dirv)); f.write(struct.pack("<3f", *side)); f.write(struct.pack("<f", blen))   # v5 len
        f.write(hp.astype("<f4").tobytes())                                    # nfr x 3
        feet = np.concatenate([to_unity_p(wp[idx["Bip001_LeftFoot"]]), to_unity_p(wp[idx["Bip001_RightFoot"]])], 1)
        f.write(feet.astype("<f4").tobytes())                                  # nfr x 6: L foot xyz, R foot xyz
        # v4 (B2): arcade world positions per frame of Head, LeftArm, RightArm, LeftHand, RightHand (contact anchors)
        anc = np.concatenate([to_unity_p(wp[idx["Bip001_" + k]]) for k in ("Head", "LeftArm", "RightArm", "LeftHand", "RightHand")], 1)
        f.write(anc.astype("<f4").tobytes())                                   # nfr x 15
        Q = np.stack([r[4] for r in rows], 1)                                  # nfr x nb x 4
        f.write(np.round(np.clip(Q, -1, 1) * 32767).astype("<i2").tobytes())
    # Sidecar cNN.arcs (v1), only when a mapped bone has a scale track: "ARCS", <iii> (1, nfr, nb = the .arcd's row count),
    # nb x <4f> the arcade bind WORLD rotation of each row's bone (Unity space, the B in D = W B^-1), <i> ns, ns x <i> row,
    # then int16 nfr x ns x 3 (/ 16384): that row's arcade LOCAL scale (its own bone axes, Unity space keeps them: the X mirror
    # conjugates rotation and diagonal scale alike). The player turns it into a localScale on the SIFAS bone
    # (ArcDance.LoadScale); the gate's fingertip reference rebuilds the arcade's skewed chain from it (sweep.py arc_scale).
    # A separate file keeps the .arcd at v5: ArcDance.Load refuses a file with bytes left over, so a section appended to the
    # .arcd would break the players already out there.
    srows = [k for k, r in enumerate(rows) if idx[r[1]] in lsd]
    sfile = f"{OUT}/{oc}.arcs"
    if srows:
        with open(sfile, "wb") as f:
            f.write(b"ARCS"); f.write(struct.pack("<iii", 1, nfr, len(rows)))
            for r in rows: f.write(struct.pack("<4f", *to_unity_q(bq[idx[r[1]]])))
            f.write(struct.pack("<i", len(srows))); f.write(struct.pack("<%di" % len(srows), *srows))
            S = np.stack([lsd[idx[rows[k][1]]] for k in srows], 1)            # nfr x ns x 3
            f.write(np.round(np.clip(S, 0, 1.99) * 16384).astype("<i2").tobytes())
    elif os.path.exists(sfile):
        os.remove(sfile)   # a re-export without scale must not leave an old sidecar behind
    # Sidecar cNN.arct (v1): the arm twist helpers' own keyed rotation (coverage item 17; ArcHd plays it on the arcade outfit
    # instead of the fitted ratios). "ARCT", <iii> (1, nfr, n), n x str arcade node name, then int16 nfr x n x 4 (/ 32767):
    # the helper's LOCAL rotation per frame (the sampled track, the bind model's rest where the dance keys none), in the
    # .arch's Unity axes (q_hd), w >= 0. The arcade plays the keys as the outfit node's local rotation whatever the outfit's
    # own bind, so ArcHd sets it as the localRotation. (A delta against the bind model's rest put on the outfit's bind went
    # wrong where the two differ: 10013 c06 keys handR_06 178 deg off its bind model's rest, which the outfits share with
    # the dance.) v2, only when a helper has a scale track (6 parts of the 123 installed songs: 10016 c05 / c08, 10025 c08,
    # 90160 c08 / c09, 90190 c09; up to 2.0 on handL_06): after the names <i> ns, ns x <i> row, then the rotations as in v1,
    # then int16 nfr x ns x 3 (/ 16384) that row's local scale in the .arch's Unity axes (arcade x, z, y, as hd_export.py).
    # ll3.exe applies it (notes/arcade_test/twist17/NOTES.md, Ghidra): 34e4e0 blends a type 2 channel into the node's scale
    # slots, 344170 / 344300 resolve them to the node's local scale and 2599e0 / cb940 scale the local matrix's axis rows,
    # 3420c0 / 342250 / 3423a0 compose world = local x parent world (cba00, full 4x4), so the helper's own vertices and its
    # children take it. Without helper scale the file stays v1, byte for byte as before. A sidecar like the .arcs: the .arcd
    # stays v5, and the players already out there read it unchanged.
    tfile = f"{OUT}/{oc}.arct"
    if twh:
        Lt = q_hd(np.stack([hl[i] for i in twh], 1)); Lt *= np.where(Lt[..., 3:4] < 0, -1, 1)   # nfr x n x 4
        trs = [k for k, i in enumerate(twh) if i in lsd]   # helper rows with a scale track
        with open(tfile, "wb") as f:
            f.write(b"ARCT"); f.write(struct.pack("<iii", 2 if trs else 1, nfr, len(twh)))
            for i in twh: wstr(f, nodes[i]["name"])
            if trs: f.write(struct.pack("<i", len(trs))); f.write(struct.pack("<%di" % len(trs), *trs))
            f.write(np.round(np.clip(Lt, -1, 1) * 32767).astype("<i2").tobytes())
            if trs:
                St = np.stack([lsd[twh[k]][:, [0, 2, 1]] for k in trs], 1)   # nfr x ns x 3, Unity axes
                f.write(np.round(np.clip(St, 0, 32767 / 16384) * 16384).astype("<i2").tobytes())
        # diagnostics: the keys against the bind model's rest, E = rest^-1 x local: twist about x and the rest (swing)
        Et = q_hd(np.stack([qmul(qconj(qeuler(nodes[i]["r"]))[None], hl[i]) for i in twh], 1)); Et *= np.where(Et[..., 3:4] < 0, -1, 1)
        sw = np.degrees(2 * np.arccos(np.clip(np.linalg.norm(Et[..., [0, 3]], axis=-1), 0, 1)))
        tw = np.degrees(2 * np.arctan2(Et[..., 0], Et[..., 3]))
        report.setdefault("twist", {})[oc] = dict(helpers=len(twh), swing_max_deg=round(float(sw.max()), 2),
                                                  twist_p95_deg=round(float(np.percentile(np.abs(tw), 95)), 1),
                                                  scale_dev={nodes[i]["name"]: round(float(np.abs(lsd[i] - 1).max()), 4) for i in twh if i in lsd})
    elif os.path.exists(tfile):
        os.remove(tfile)
    unmapped = sorted(nodes[i]["name"] for i in lsd if i not in {idx[r[1]] for r in rows} and i not in twh)
    if unmapped: report.setdefault("scale_unmapped", {})[oc] = unmapped
    if os.environ.get("ARCFK") == "1":
        # measurement only (ARCFK=1): the arcade's own world joint positions per frame (Unity space, arcade metres) under the
        # SIFAS names, mapped bones plus the direction targets (Index1, Pinky1, finger 4 ...), for checks against the arcade
        # on any song (notes/arcade_test/measure/work/arc_palm.py --fk). The player files above are unchanged.
        can = {}
        for s, a, sd, ad in bm:
            if a in idx: can[s] = idx[a]
            if ad and sd and ad[1] in idx: can.setdefault(sd[1], idx[ad[1]])
        names = sorted(n for n, i in can.items() if i in wp)
        np.savez_compressed(f"{OUT}/arcfk_{oc}.npz", names=np.array(names), fps=float(mot["fps"]),
                            pos=np.stack([to_unity_p(wps.get(can[n], wp[can[n]])) for n in names], 1).astype("<f4"))   # scaled FK (as shown)
    up = to_unity_p(bp[idx["Bip001_LeftForeArm"]] - bp[idx["Bip001_LeftArm"]])
    report[oc] = dict(arcade=cc, model=mname, bindErr_mm=round(bind_err * 1000, 2), dance=dname, frames=nfr, fps=mot["fps"], arcLeg=round(float(arcLeg), 4),
                      hipsBindY=round(float(hbp[1]), 4), maxScaleDev=round(smax, 4), scaleRows=len(srows), bones=len(rows), arm_len=[round(x, 4) for x in arm_len],
                      hips_xz_mean=np.round(hp[:, [0, 2]].mean(0), 3).tolist(),
                      hips_xz_at_f1080=np.round(hp[min(1080, nfr - 1)][[0, 2]], 3).tolist(),
                      hips_y_min_max=[round(float(hp[:, 1].min()), 3), round(float(hp[:, 1].max()), 3)],
                      L_upperarm_bind_dir=np.round(up / np.linalg.norm(up), 3).tolist())
    print(oc, json.dumps(report[oc]), flush=True)


def export_camera(report):
    name, b = find(SONGPAC, "canm")
    chunks, pos = {}, 0
    while pos + 12 <= len(b):
        tag = b[pos:pos + 4]
        if tag == b"\0\0\0\0": break
        size = struct.unpack_from("<I", b, pos + 4)[0]
        chunks.setdefault(tag, pos + 12)
        pos = (pos + 12 + size + 3) & ~3
    h = chunks[b"BSCM"]
    ver, fps, nfr, npk, nrk, _z, nfk = struct.unpack_from("<4sffIIII", b, h)
    pp, rp, _, fp = struct.unpack_from("<4Q", b, h + 0x48)

    def keys(ptr, n, fmt, size):
        out = [struct.unpack_from("<II" + fmt, b, ptr + size * k) for k in range(n)]
        return [(float(k[0]), k[2:]) for k in out], sorted(set(k[1] for k in out)), [int(k[0]) for k in out if k[1] == 2]
    pk, pfl, pcut = keys(pp, npk, "3f", 20); rk, rfl, rcut = keys(rp, nrk, "4f", 24); fk, ffl, fcut = keys(fp, nfk, "f", 12)
    n = int(round(nfr))
    # Cut marks (flag 2). Measured on HPT / WBNW / Bokutachi: the flag sits on the LAST frame of the old shot (the jump goes from
    # the flagged frame to the next; none of the 174 flagged frames is reached by a jump), the three tracks flag the same frames,
    # and every unflagged frame-to-frame move > 0.3 m is a fast continuous sweep, not a cut. v2 stores them so the player never
    # blends across a cut.
    cuts = [c for c in sorted(set(pcut) | set(rcut) | set(fcut)) if 0 <= c < n - 1]
    P = to_unity_p(sample_track(pk, n, False)); R = to_unity_q(sample_track(rk, n, True)); F = sample_track(fk, n, False)[:, 0]
    with open(f"{OUT}/{SONG}.arcc", "wb") as f:
        f.write(b"ARCC"); f.write(struct.pack("<iif", 2, n, float(fps)))
        f.write(np.concatenate([P, R, F[:, None]], 1).astype("<f4").tobytes())   # n x 8: pos xyz, rot xyzw, fov (vertical deg)
        f.write(struct.pack("<i", len(cuts))); f.write(np.array(cuts, "<i4").tobytes())   # v2: last frame of each shot before a cut
    interest = export_interest(name, n, P, F)
    fwd = qrot(R, np.tile([0, 0, -1.0], (n, 1)))
    report["camera"] = dict(interest=interest,file=name, version=ver.decode(errors="replace").strip("\0"), fps=fps, frames=n, keys=[npk, nrk, nfk],
                            flags=[pfl, rfl, ffl], cuts=len(cuts), cut_tracks_agree=(set(pcut) == set(rcut) == set(fcut)), pos_min=np.round(P.min(0), 2).tolist(), pos_max=np.round(P.max(0), 2).tolist(),
                            fov_min_max=[round(float(F.min()), 2), round(float(F.max()), 2)],
                            f0=dict(pos=np.round(P[0], 3).tolist(), fwd=np.round(fwd[0], 3).tolist(), fov=round(float(F[0]), 2)))
    print("camera", json.dumps(report["camera"]), flush=True)


def export_interest(cam_name, n, P, F):
    """Sidecar <music>.arci (v1): the Camera_Interest node of the camera's .bmarc (the mdl next to the .bscam, same stem) per
    camera frame, Unity space, for the record 112 interest DOF (ArcCam). ll3.exe FUN_140142320 loads that mdl with the camera
    and finds its node "Camera_Interest"; FUN_140142780 plays its animation on the camera's clock (camera time + the entry's
    offset, the same time FUN_140142850 gives the camera), so frame f here is camera frame f. FUN_140143680 takes the node's
    world position (13ca90 / 13cad0) and its distance to the camera eye. World = bml_axisNode (rotation x -90 deg: Z-up -> Y-up,
    (x, y, z) -> (x, z, -y); the node's own rest is overwritten by its translation track) then the X mirror of the camera.
    Layout: "ARCI", <ii> (1, n), n x 3 f32 (x, y, z). No such node: no file (an old one is removed); 112 then has no interest
    (the exe leaves the filter as it was, ArcCam does the same). Returns a report dict."""
    dst = f"{OUT}/{SONG}.arci"
    mname = cam_name.rsplit(".", 1)[0] + ".bmarc"
    mdl = next((p for t, nm, p in walk(open(SONGPAC, "rb").read()) if t == "mdl" and nm == mname), None)
    tr = B.parse_motion(mdl)["tracks"].get("Camera_Interest", {}) if mdl is not None else {}
    if 0 not in tr:
        if os.path.exists(dst): os.remove(dst)
        return dict(file=mname if mdl is not None else None, node=False)
    I = sample_track(tr[0], n, False)
    I = to_unity_p(np.stack([I[:, 0], I[:, 2], -I[:, 1]], 1))
    with open(dst, "wb") as f:
        f.write(b"ARCI"); f.write(struct.pack("<ii", 1, n)); f.write(I.astype("<f4").tobytes())
    d = np.linalg.norm(I - P, axis=1); act = F < 20
    return dict(file=mname, node=True, keys=len(tr[0]), d_median_fov_lt20=round(float(np.median(d[act])), 2) if act.any() else None,
                frames_fov_lt20=int(act.sum()))


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    # the report is written whatever happens (a failed export records its error), and a stale one from an older run is gone
    if os.path.exists(f"{OUT}/export_report.json"): os.remove(f"{OUT}/export_report.json")
    # and so are the dance parts of an older run: a member skipped now (no dance file) or a SIFAS id of another lineup must not
    # leave its cNN.arcd / .arcs / .arct beside the new ones (the install copies every c*.arcd of this folder)
    for fn in os.listdir(OUT):
        if fn[:1] == "c" and fn[1:].split(".")[0].isdigit() and fn.split(".")[-1] in ("arcd", "arcs", "arct"): os.remove(f"{OUT}/{fn}")
    rep = {}
    try:
        export_camera(rep)
        for n, sid in zip(ARC_IDS, SIF_IDS):
            if not os.path.exists(f"/g/live/{SONG}/c%02d_{SONG}.pac" % n): rep.setdefault("no_dance", []).append(n); continue
            export_member(n, sid, rep)
    except BaseException as e:
        rep["error"] = repr(e); raise
    finally:
        json.dump(rep, open(f"{OUT}/export_report.json", "w"), indent=1, default=str)
