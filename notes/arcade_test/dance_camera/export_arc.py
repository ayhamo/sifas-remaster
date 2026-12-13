"""Arcade (SIFAC ll3) Snow halation dance + camera -> compact files for the SIFAS MV player (-arcdance / -arccam).
Run: bash run.sh export_arc.py [member numbers]   (python:3.12-slim + numpy; /g arcade root, /tools ll3 tools, /w this folder).
Dance  out/cNN.arcd: per frame (60 fps, arcade dance clock) the WORLD rotation delta from bind D(t) = R(t) R_bind^-1 of each
       mapped arcade bone and the Bip001_Hips world position, both in Unity space (bml_axisNode Z-up->Y-up, then X mirror).
       The player retargets: bone.rotation = D(t) * FromTo(sifasRestDir, arcBindDir) * sifasRestRotation.
Camera out/0020.arcc: BSCM position / rotation / fov per frame, converted the same way (camera looks along local -Z)."""
import sys, struct, math, json, os
sys.path.insert(0, "/tools"); sys.path.insert(0, "/deps")
import numpy as np
import bmar_dump as B
from pac_list import parse_arc, unpack_cmp

SONG = "0020"
OUT = "/w/out"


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


def qeuler(r):  # arcade bind Euler radians, R = Rz Ry Rx
    def ax(i, a):
        v = [0.0, 0.0, 0.0, math.cos(a / 2)]; v[i] = math.sin(a / 2); return np.array(v)
    return qmul(qmul(ax(2, r[2]), ax(1, r[1])), ax(0, r[0]))


def sample_track(keys, nfr, quat):
    f = np.array([k[0] for k in keys], float); v = np.array([k[1] for k in keys], float)
    if quat:  # consecutive keys in one hemisphere so nlerp takes the short arc
        for i in range(1, len(v)):
            if np.dot(v[i - 1], v[i]) < 0: v[i] = -v[i]
    fr = np.arange(nfr, dtype=float)
    j = np.clip(np.searchsorted(f, fr, side="right") - 1, 0, len(f) - 1)
    j1 = np.minimum(j + 1, len(f) - 1)
    span = f[j1] - f[j]
    t = np.where(span > 0, np.clip((fr - f[j]) / np.where(span > 0, span, 1), 0, 1), 0)[:, None]
    out = v[j] + (v[j1] - v[j]) * t
    if quat: out /= np.linalg.norm(out, axis=1, keepdims=True)
    return out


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


def export_member(n, report):
    cc = "c%02d" % n
    mname, model = find(f"/g/chr/{cc}/{cc}.pac", "mdl")
    nodes = arc_nodes(model)
    idx = {nd["name"]: i for i, nd in enumerate(nodes)}
    for nd in nodes: nd["parent"] = idx.get(nd["pname"], -1)
    dname, dpac = find(f"/g/live/{SONG}/{cc}_{SONG}.pac", "mot")
    mot = B.parse_motion(dpac)
    nfr = int(round(mot["frames"]))
    bm = bone_map()
    need = set()
    for s, a, sd, ad in bm:
        for x in [a] + (list(ad) if ad else []):
            i = idx.get(x)
            while i is not None and i >= 0 and i not in need:
                need.add(i); p = nodes[i]["parent"]; i = p if p is not None and p >= 0 and p != i else None
    wq, wp, bq, bp = {}, {}, {}, {}
    smax = 0.0
    def depth(i):
        d = 0
        while nodes[i]["parent"] >= 0: i = nodes[i]["parent"]; d += 1
        return d
    for i in sorted(need, key=depth):  # parents before children
        nd = nodes[i]; tr = mot["tracks"].get(nd["name"], {})
        rq = qeuler(nd["r"]); t0 = np.array(nd["t"], float)
        lq = sample_track(tr[3], nfr, True) if 3 in tr else np.tile(rq, (nfr, 1))
        lt = sample_track(tr[0], nfr, False) if 0 in tr else np.tile(t0, (nfr, 1))
        if 2 in tr: smax = max(smax, float(np.abs(np.array([k[1] for k in tr[2]]) - 1).max()))
        p = nd["parent"]
        if p is None or p < 0 or p not in wq:
            wq[i], wp[i], bq[i], bp[i] = lq, lt, rq, t0
        else:
            wq[i] = qmul(wq[p], lq); wp[i] = wp[p] + qrot(wq[p], lt)
            bq[i] = qmul(bq[p], rq); bp[i] = bp[p] + qrot(bq[p][None], t0[None])[0]
    hips = idx["Bip001_Hips"]
    hp = to_unity_p(wp[hips]); hbp = to_unity_p(bp[hips])
    def leg(S):
        u, l, f = (bp[idx["Bip001_%s%s" % (S, k)]] for k in ("UpLeg", "Leg", "Foot"))
        return np.linalg.norm(u - l) + np.linalg.norm(l - f)
    arcLeg = (leg("Left") + leg("Right")) / 2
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
        rows.append((s, a, sd, dirv, D))
    with open(f"{OUT}/{cc}.arcd", "wb") as f:
        fb = (to_unity_p(bp[idx["Bip001_LeftFoot"]])[1] + to_unity_p(bp[idx["Bip001_RightFoot"]])[1]) / 2
        f.write(b"ARCD"); f.write(struct.pack("<iiffff", 2, nfr, float(mot["fps"]), float(arcLeg), float(hbp[1]), float(fb)))
        f.write(struct.pack("<i", len(rows)))
        for s, a, sd, dirv, D in rows:
            wstr(f, s); wstr(f, a); wstr(f, sd[0] if sd else ""); wstr(f, sd[1] if sd else "")
            f.write(struct.pack("<3f", *dirv))
        f.write(hp.astype("<f4").tobytes())                                    # nfr x 3
        feet = np.concatenate([to_unity_p(wp[idx["Bip001_LeftFoot"]]), to_unity_p(wp[idx["Bip001_RightFoot"]])], 1)
        f.write(feet.astype("<f4").tobytes())                                  # nfr x 6: L foot xyz, R foot xyz
        Q = np.stack([r[4] for r in rows], 1)                                   # nfr x nb x 4
        f.write(np.round(np.clip(Q, -1, 1) * 32767).astype("<i2").tobytes())
    up = to_unity_p(bp[idx["Bip001_LeftForeArm"]] - bp[idx["Bip001_LeftArm"]])
    report[cc] = dict(model=mname, dance=dname, frames=nfr, fps=mot["fps"], arcLeg=round(float(arcLeg), 4),
                      hipsBindY=round(float(hbp[1]), 4), maxScaleDev=round(smax, 4), bones=len(rows),
                      hips_xz_mean=np.round(hp[:, [0, 2]].mean(0), 3).tolist(),
                      hips_xz_at_f1080=np.round(hp[1080][[0, 2]], 3).tolist(),
                      hips_y_min_max=[round(float(hp[:, 1].min()), 3), round(float(hp[:, 1].max()), 3)],
                      L_upperarm_bind_dir=np.round(up / np.linalg.norm(up), 3).tolist())
    print(cc, json.dumps(report[cc]), flush=True)


def export_camera(report):
    name, b = find(f"/g/live/{SONG}/{SONG}.pac.arcade", "canm")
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
        return [(float(k[0]), k[2:]) for k in out], sorted(set(k[1] for k in out))
    pk, pfl = keys(pp, npk, "3f", 20); rk, rfl = keys(rp, nrk, "4f", 24); fk, ffl = keys(fp, nfk, "f", 12)
    n = int(round(nfr))
    P = to_unity_p(sample_track(pk, n, False)); R = to_unity_q(sample_track(rk, n, True)); F = sample_track(fk, n, False)[:, 0]
    with open(f"{OUT}/{SONG}.arcc", "wb") as f:
        f.write(b"ARCC"); f.write(struct.pack("<iif", 1, n, float(fps)))
        f.write(np.concatenate([P, R, F[:, None]], 1).astype("<f4").tobytes())   # n x 8: pos xyz, rot xyzw, fov (vertical deg)
    fwd = qrot(R, np.tile([0, 0, -1.0], (n, 1)))
    report["camera"] = dict(file=name, version=ver.decode(errors="replace").strip("\0"), fps=fps, frames=n, keys=[npk, nrk, nfk],
                            flags=[pfl, rfl, ffl], pos_min=np.round(P.min(0), 2).tolist(), pos_max=np.round(P.max(0), 2).tolist(),
                            fov_min_max=[round(float(F.min()), 2), round(float(F.max()), 2)],
                            f0=dict(pos=np.round(P[0], 3).tolist(), fwd=np.round(fwd[0], 3).tolist(), fov=round(float(F[0]), 2)))
    print("camera", json.dumps(report["camera"]), flush=True)


if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    rep = {}
    export_camera(rep)
    for n in [int(x) for x in (sys.argv[1:] or range(1, 10))]:
        export_member(n, rep)
    json.dump(rep, open(f"{OUT}/export_report.json", "w"), indent=1, default=str)
