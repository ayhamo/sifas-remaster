"""Bake SIFAS Shuriken particle systems (live_timeline bundle) into per-particle key tracks for the postfx hook.

Offline simulation of the ParticleSystems that the stage's CustomControlTracks spawn (prefab, clip start/duration,
offset), in Unity space at 60 Hz, then converted to arcade stage space (x, y, z) = (-x, -z, y) and written as
postfx_par_<live>.bin for postfx/postfx.cpp (draw_par).

Modules: Initial, Shape (sphere, hemisphere, cone, box, circle, edge, rectangle), Emission (rate, bursts), Velocity
(+ orbital, radial, speed modifier), Limit velocity (dampen, drag), Size, Rotation, Color, Texture sheet, birth
sub-emitters with Inherit velocity, gravity. Renderer: billboard (view / local alignment), horizontal billboard, mesh.
Dense emitters are thinned to ~PAR_BUDGET live particles with the alpha raised to match (additive only).

usage: python sifas_particles.py BUNDLE SCENE.json OUT.bin [OFFSET] [SKIP_PREFIX,...]
File (little endian): "PPA1"; u32 ntex, per texture u32 w, h, w*h*4 RGBA8; u32 nmesh, per mesh u32 nv, ni,
nv x (x y z u v), ni x u32; u32 nsys, per system: u32 tex, blend (0 add, 1 alpha), mode (0 view billboard,
1 local billboard, 2 horizontal, 4 mesh), mesh, tilesX, tilesY, npart, nkeys; f32 tint rgba, axisR xyz, axisU xyz,
t0, t1, keyDt, maxLife; 2 x 64 rgba colour-over-lifetime LUT (min, max gradient); npart x (f32 birth, span (last key),
u32 first, n, f32 lifetime, lut random); nkeys x 16 f32 (x y z, q xyzw | roll, sx sy sz,
r g b a, 0, frame).
"""
import io, json, math, os, re, struct, sys
import numpy as np
import UnityPy
from PIL import Image

DT = 1 / 60.0
REC = 2                                   # record every 2nd step (30 Hz)
BUDGET = int(os.environ.get("PAR_BUDGET", "1500"))
C = np.array([[-1, 0, 0], [0, 0, -1], [0, 1, 0]], float)


# ---------- curves ----------
def curve(cv, x):
    k = cv["m_Curve"]; x = np.asarray(x, float)
    if not k: return np.zeros_like(x)
    if len(k) == 1: return np.full_like(x, k[0]["value"])
    t = np.array([e["time"] for e in k]); v = np.array([e["value"] for e in k])
    mo = np.array([e["outSlope"] for e in k], float); mi = np.array([e["inSlope"] for e in k], float)
    xc = np.clip(x, t[0], t[-1]); i = np.clip(np.searchsorted(t, xc, "right") - 1, 0, len(k) - 2)
    t0, t1, v0, v1, m0, m1 = t[i], t[i + 1], v[i], v[i + 1], mo[i], mi[i + 1]
    d = np.maximum(t1 - t0, 1e-9); s = (xc - t0) / d
    step = ~np.isfinite(m0) | ~np.isfinite(m1)
    m0 = np.where(np.isfinite(m0), m0, 0); m1 = np.where(np.isfinite(m1), m1, 0)
    s2, s3 = s * s, s * s * s
    h = (2 * s3 - 3 * s2 + 1) * v0 + (s3 - 2 * s2 + s) * d * m0 + (-2 * s3 + 3 * s2) * v1 + (s3 - s2) * d * m1
    return np.where(step, v0, h)


def mm(c, x, r):
    m = c["minMaxState"]; x = np.asarray(x, float); r = np.asarray(r, float)
    if m == 0: return np.full(np.broadcast(x, r).shape, c["scalar"])
    if m == 1: return curve(c["maxCurve"], x) * c["scalar"] + 0 * r
    if m == 2: return (curve(c["minCurve"], x) + (curve(c["maxCurve"], x) - curve(c["minCurve"], x)) * r) * c["scalar"]
    return c["minScalar"] + (c["scalar"] - c["minScalar"]) * r + 0 * x


def grad(g, x):
    x = np.atleast_1d(np.asarray(x, float)); out = np.zeros((len(x), 4))
    for ch, nk, tk in ((slice(0, 3), g["m_NumColorKeys"], "ctime"), (3, g["m_NumAlphaKeys"], "atime")):
        ts = np.array([g["%s%d" % (tk, i)] / 65535.0 for i in range(nk)])
        vs = np.array([[g["key%d" % i][c] for c in ("rgb" if ch != 3 else "a")] for i in range(nk)])
        if g.get("m_Mode", 0) == 1:
            i = np.clip(np.searchsorted(ts, x, "left"), 0, nk - 1); val = vs[i]
        else:
            val = np.stack([np.interp(x, ts, vs[:, j]) for j in range(vs.shape[1])], 1)
        out[:, ch] = val if ch != 3 else val[:, 0]
    return out


def col(c):
    return np.array([c["r"], c["g"], c["b"], c["a"]])


def mmgrad(g, x, r):
    m = g["minMaxState"]; x = np.atleast_1d(np.asarray(x, float)); r = np.atleast_1d(r)[:, None] + 0 * x[:, None]
    if m == 0: return np.tile(col(g["maxColor"]), (len(x), 1))
    if m == 1: return grad(g["maxGradient"], x)
    if m == 2: return col(g["minColor"]) + (col(g["maxColor"]) - col(g["minColor"])) * r
    if m == 3: return grad(g["minGradient"], x) + (grad(g["maxGradient"], x) - grad(g["minGradient"], x)) * r
    return grad(g["maxGradient"], r[:, 0])


# ---------- math ----------
def qmat(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def euler(e):                               # Unity Quaternion.Euler (radians, ZXY applied: R = Ry Rx Rz), batched
    e = np.atleast_2d(e); cx, cy, cz = np.cos(e.T); sx, sy, sz = np.sin(e.T)
    R = np.empty((len(e), 3, 3))
    R[:, 0, 0] = cy * cz + sy * sx * sz; R[:, 0, 1] = -cy * sz + sy * sx * cz; R[:, 0, 2] = sy * cx
    R[:, 1, 0] = cx * sz; R[:, 1, 1] = cx * cz; R[:, 1, 2] = -sx
    R[:, 2, 0] = -sy * cz + cy * sx * sz; R[:, 2, 1] = sy * sz + cy * sx * cz; R[:, 2, 2] = cy * cx
    return R


def mat2quat(M):                            # batched rotation matrices -> (x, y, z, w)
    q = np.empty((len(M), 4)); tr = M[:, 0, 0] + M[:, 1, 1] + M[:, 2, 2]
    for i in range(len(M)):
        m = M[i]
        if tr[i] > 0:
            s = math.sqrt(tr[i] + 1) * 2; q[i] = ((m[2, 1] - m[1, 2]) / s, (m[0, 2] - m[2, 0]) / s, (m[1, 0] - m[0, 1]) / s, s / 4)
        elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
            s = math.sqrt(1 + m[0, 0] - m[1, 1] - m[2, 2]) * 2; q[i] = (s / 4, (m[0, 1] + m[1, 0]) / s, (m[0, 2] + m[2, 0]) / s, (m[2, 1] - m[1, 2]) / s)
        elif m[1, 1] > m[2, 2]:
            s = math.sqrt(1 + m[1, 1] - m[0, 0] - m[2, 2]) * 2; q[i] = ((m[0, 1] + m[1, 0]) / s, s / 4, (m[1, 2] + m[2, 1]) / s, (m[0, 2] - m[2, 0]) / s)
        else:
            s = math.sqrt(1 + m[2, 2] - m[0, 0] - m[1, 1]) * 2; q[i] = ((m[0, 2] + m[2, 0]) / s, (m[1, 2] + m[2, 1]) / s, s / 4, (m[1, 0] - m[0, 1]) / s)
    return q


def unit(n, rng):
    v = rng.normal(size=(n, 3)); return v / np.linalg.norm(v, axis=1, keepdims=True)


# ---------- bundle ----------
class Bundle:
    def __init__(self, path):
        self.env = UnityPy.load(path); self.objs = {o.path_id: o for o in self.env.objects}; self.tt = {}

    def T(self, pid):
        if pid not in self.tt: self.tt[pid] = self.objs[pid].read_typetree()
        return self.tt[pid]

    def comp(self, go, name):
        for c in self.T(go)["m_Component"]:
            o = self.objs.get(c["component"]["m_PathID"])
            if o and o.type.name == name: return c["component"]["m_PathID"]

    def world(self, go):                    # Unity 4x4 (column vectors) of a GameObject within its prefab
        M = np.eye(4); p = self.comp(go, "Transform")
        while p:
            d = self.T(p); L = np.eye(4)
            q = d["m_LocalRotation"]; s = d["m_LocalScale"]; t = d["m_LocalPosition"]
            L[:3, :3] = qmat((q["x"], q["y"], q["z"], q["w"])) * np.array([s["x"], s["y"], s["z"]])
            L[:3, 3] = (t["x"], t["y"], t["z"]); M = L @ M; p = d["m_Father"]["m_PathID"]
        return M

    def prefab_systems(self, name):        # ParticleSystems under the prefab root GameObject `name`
        out = []
        for o in self.env.objects:
            if o.type.name != "ParticleSystem": continue
            d = self.T(o.path_id); go = d["m_GameObject"]["m_PathID"]
            p = self.comp(go, "Transform")
            while p and self.T(p)["m_Father"]["m_PathID"]: p = self.T(p)["m_Father"]["m_PathID"]
            if self.T(self.T(p)["m_GameObject"]["m_PathID"])["m_Name"] == name: out.append(o.path_id)
        return out


# ---------- simulation ----------
class Sim:
    """One ParticleSystem instance from t=0 (system time) for `dur` seconds; returns recorded rows."""

    def __init__(self, B, pid, M, rng):
        self.B, self.d, self.M, self.rng = B, B.T(pid), M, rng
        self.Minv = np.linalg.inv(M[:3, :3])
        self.subs = []
        sm = self.d["SubModule"]
        if sm["enabled"]:
            for s in sm["subEmitters"]:
                if s["type"] == 0 and s["emitter"]["m_PathID"] in B.objs: self.subs.append(s["emitter"]["m_PathID"])

    def shape(self, n, tn):
        sh, rng = self.d["ShapeModule"], self.rng
        pos = np.zeros((n, 3)); dirs = np.tile([0.0, 0, 1], (n, 1))
        if sh["enabled"]:
            ty = sh["type"]; R = sh["radius"]["value"] if isinstance(sh["radius"], dict) else sh["radius"]
            th = sh.get("radiusThickness", 1.0); arc = math.radians(sh["arc"]["value"] if isinstance(sh.get("arc"), dict) else 360)
            u = rng.random(n); phi = rng.random(n) * arc
            if ty in (0, 1, 2, 3):
                dirs = unit(n, rng)
                if ty in (2, 3): dirs[:, 2] = np.abs(dirs[:, 2])
                rr = R * (1 - th * (1 - np.cbrt(u))) if ty in (0, 2) else np.full(n, R)
                pos = dirs * rr[:, None]
            elif ty in (4, 7, 8, 9):
                rr = R * (1 - th * (1 - np.sqrt(u))) if ty in (4, 8) else np.full(n, R)
                tilt = math.radians(sh["angle"]) * rr / max(R, 1e-6)
                pos = np.stack([rr * np.cos(phi), rr * np.sin(phi), np.zeros(n)], 1)
                dirs = np.stack([np.sin(tilt) * np.cos(phi), np.sin(tilt) * np.sin(phi), np.cos(tilt)], 1)
                if ty in (8, 9): pos = pos + dirs * (sh["length"] * rng.random(n))[:, None]
            elif ty in (5, 15, 16):
                pos = rng.random((n, 3)) - 0.5
            elif ty in (10, 11):
                rr = R * (1 - th * (1 - np.sqrt(u))) if ty == 10 else np.full(n, R)
                pos = np.stack([rr * np.cos(phi), rr * np.sin(phi), np.zeros(n)], 1)
                dirs = np.stack([np.cos(phi), np.sin(phi), np.zeros(n)], 1)
            elif ty == 12:
                pos = np.stack([R * (2 * u - 1), np.zeros(n), np.zeros(n)], 1); dirs = np.tile([0.0, 1, 0], (n, 1))
            elif ty == 18:
                pos = np.concatenate([rng.random((n, 2)) - 0.5, np.zeros((n, 1))], 1)
            sc = np.array([sh["m_Scale"][k] for k in "xyz"]); rot = euler(np.radians([sh["m_Rotation"][k] for k in "xyz"]))[0]
            tr = np.array([sh["m_Position"][k] for k in "xyz"])
            pos = (pos * sc) @ rot.T + tr; dirs = dirs @ rot.T
            a = sh.get("randomDirectionAmount", 0)
            if a: dirs = dirs + (unit(n, rng) - dirs) * a
            a = sh.get("sphericalDirectionAmount", 0)
            if a: dirs = dirs + (pos / np.maximum(np.linalg.norm(pos, axis=1, keepdims=True), 1e-6) - dirs) * a
            dirs /= np.maximum(np.linalg.norm(dirs, axis=1, keepdims=True), 1e-9)
            a = sh.get("randomPositionAmount", 0)
            if a: pos = pos + unit(n, rng) * (rng.random((n, 1)) * a)
        return pos, dirs

    def run(self, dur, prewarm_ok=True, emit_at=None, thin=1.0, t_offset=0.0):
        """emit_at: None (own transform) or (times, positions(local), velocities) for a sub-emitter attached to a parent."""
        d, rng = self.d, self.rng; im = d["InitialModule"]; em = d["EmissionModule"]
        sdur = max(d["lengthInSec"], 1e-3); loop = d["looping"]
        pre = sdur if (loop and d["prewarm"] and prewarm_ok) else 0.0
        delay = float(mm(d["startDelay"], 0, rng.random())) if not pre else 0.0
        nsteps = int(math.ceil((dur + pre) / DT))
        P = {k: np.zeros((0,) + s) for k, s in (("pos", (3,)), ("vel", (3,)), ("age", ()), ("life", ()), ("size0", (3,)),
             ("rot", (3,)), ("col0", (4,)), ("grav", ()), ("r", (8,)), ("id", ()), ("w", (3,)))}
        rows = []; acc = 0.0; nid = 0; fired = set(); subs_out = []
        g_local = self.Minv @ np.array([0, -9.81, 0])
        vm, cm, sm, rm, cl, uv, sz = (d[k] for k in ("VelocityModule", "ColorModule", "SizeModule", "RotationModule",
                                                    "ClampVelocityModule", "UVModule", "SizeModule"))
        for step in range(nsteps):
            ts = step * DT - pre                           # timeline-relative time (0 = clip start)
            st = step * DT - delay                         # system time
            new = 0; npos = None
            if st >= 0 and em["enabled"] and (loop or st <= sdur):
                tn = (st % sdur) / sdur if loop else min(st / sdur, 1)
                if emit_at is None:
                    acc += float(mm(em["rateOverTime"], tn, 0.5)) * DT * thin
                    new = int(acc); acc -= new
                    it = int(st // sdur) if loop else 0
                    for bi, b in enumerate(em["m_Bursts"]):
                        cyc = b["cycleCount"] or 10 ** 6
                        for c in range(cyc):
                            bt = it * sdur + b["time"] + c * b["repeatInterval"]
                            if bt > st or (b["time"] + c * b["repeatInterval"]) > sdur: break
                            if (bi, it, c) in fired: continue
                            fired.add((bi, it, c))
                            if rng.random() <= b["probability"]:
                                k = b["countCurve"]; cnt = k["scalar"] if k["minMaxState"] == 0 else rng.uniform(k["minScalar"], k["scalar"])
                                new += int(round(cnt * thin))
                else:
                    et, ep, ev = emit_at                   # parent track: emit along it while the parent lives
                    if et[0] <= ts <= et[-1]:
                        acc += float(mm(em["rateOverTime"], tn, 0.5)) * DT * thin
                        new = int(acc); acc -= new
                        if new:
                            j = min(np.searchsorted(et, ts), len(et) - 1); npos = (ep[j], ev[j])
            if new:
                n = new; r = rng.random((n, 8))
                pos, dirs = self.shape(n, tn)
                speed = mm(im["startSpeed"], tn, r[:, 0])
                vel = dirs * speed[:, None]
                if npos is not None:
                    pos = pos + npos[0]
                    iv = d["InheritVelocityModule"]
                    if iv["enabled"]: vel = vel + npos[1] * float(mm(iv["m_Curve"], 0, 0.5))
                life = mm(im["startLifetime"], tn, r[:, 1])
                if im["size3D"]:
                    s0 = np.stack([mm(im["startSize"], tn, r[:, 2]), mm(im["startSizeY"], tn, rng.random(n)), mm(im["startSizeZ"], tn, rng.random(n))], 1)
                else:
                    s = mm(im["startSize"], tn, r[:, 2]); s0 = np.stack([s, s, s], 1)
                if im["rotation3D"]:
                    rot = np.stack([mm(im["startRotationX"], tn, rng.random(n)), mm(im["startRotationY"], tn, rng.random(n)), mm(im["startRotation"], tn, r[:, 3])], 1)
                else:
                    rot = np.stack([np.zeros(n), np.zeros(n), mm(im["startRotation"], tn, r[:, 3])], 1)
                flip = rng.random(n) < im.get("randomizeRotationDirection", 0)
                rot[flip] *= -1
                c0 = mmgrad(im["startColor"], np.full(n, tn), r[:, 4])
                grav = mm(im["gravityModifier"], tn, r[:, 5])
                w = np.zeros((n, 3))
                if rm["enabled"]:
                    rr = rng.random((n, 3))
                    if rm["separateAxes"]: w = np.stack([mm(rm["x"], 0, rr[:, 0]), mm(rm["y"], 0, rr[:, 1]), mm(rm["curve"], 0, rr[:, 2])], 1)
                    else: w[:, 2] = mm(rm["curve"], 0, rr[:, 2])
                    w *= np.where(flip, -1, 1)[:, None]
                age0 = rng.random(n) * DT
                add = dict(pos=pos, vel=vel, age=age0, life=life, size0=s0, rot=rot, col0=c0, grav=grav, r=r,
                           id=np.arange(nid, nid + n, dtype=float), w=w)
                nid += n
                for k in P: P[k] = np.concatenate([P[k], add[k]])
            n = len(P["age"])
            if not n: continue
            P["age"] += DT
            alive = P["age"] < P["life"]
            if not alive.all():
                for k in P: P[k] = P[k][alive]
                n = len(P["age"])
                if not n: continue
            x = P["age"] / P["life"]; r = P["r"]
            av = np.zeros((n, 3))
            if vm["enabled"]:
                av = np.stack([mm(vm["x"], x, r[:, 6]), mm(vm["y"], x, r[:, 6]), mm(vm["z"], x, r[:, 6])], 1)
                av *= mm(vm["speedModifier"], x, 0.5)[:, None] if "speedModifier" in vm else 1
                if vm.get("inWorldSpace"): av = av @ self.Minv.T
                o = np.stack([mm(vm["orbitalX"], x, r[:, 7]), mm(vm["orbitalY"], x, r[:, 7]), mm(vm["orbitalZ"], x, r[:, 7])], 1)
                if np.any(o):
                    off = np.array([vm["orbitalOffsetX"]["scalar"], vm["orbitalOffsetY"]["scalar"], vm["orbitalOffsetZ"]["scalar"]])
                    R = euler(o * DT); q = P["pos"] - off
                    P["pos"] = np.einsum("nij,nj->ni", R, q) + off
                rad = mm(vm["radial"], x, r[:, 7])
                if np.any(rad):
                    q = P["pos"]; av += q / np.maximum(np.linalg.norm(q, axis=1, keepdims=True), 1e-6) * rad[:, None]
            P["vel"] += g_local * P["grav"][:, None] * DT
            if cl["enabled"]:
                tot = P["vel"] + av; damp = 1 - (1 - cl["dampen"]) ** (DT * 30)
                if cl["separateAxis"]:
                    lim = np.stack([mm(cl[k], x, r[:, 5]) for k in "xyz"], 1)
                    ex = np.abs(tot) > lim
                    tot = np.where(ex, tot - (tot - np.sign(tot) * lim) * damp, tot)
                else:
                    lim = mm(cl["magnitude"], x, r[:, 5]); sp = np.linalg.norm(tot, axis=1)
                    k = sp > lim
                    f = np.where(k, 1 - (1 - lim / np.maximum(sp, 1e-9)) * damp, 1.0)
                    tot = tot * f[:, None]
                drag = mm(cl["drag"], x, 0.5)
                if np.any(drag): tot = tot * np.maximum(0, 1 - drag * DT)[:, None]
                P["vel"] = tot - av
            P["pos"] += (P["vel"] + av) * DT
            if rm["enabled"]:
                if rm["separateAxes"] and (rm["x"]["minMaxState"] in (1, 2) or rm["curve"]["minMaxState"] in (1, 2)):
                    P["w"] = np.stack([mm(rm["x"], x, r[:, 3]), mm(rm["y"], x, r[:, 3]), mm(rm["curve"], x, r[:, 3])], 1)
                P["rot"] += P["w"] * DT
            if self.subs: subs_out.append((ts, P["id"].copy(), P["pos"].copy(), (P["vel"] + av).copy()))
            if step % REC or ts < 0: continue
            size = P["size0"].copy()
            if sz["enabled"]:
                if sz["separateAxes"]: size *= np.stack([mm(sz["curve"], x, r[:, 2]), mm(sz["y"], x, r[:, 2]), mm(sz["z"], x, r[:, 2])], 1)
                else: size *= mm(sz["curve"], x, r[:, 2])[:, None]
            c = P["col0"].copy()
            if cm["enabled"] and cm["gradient"]["minMaxState"] == 4: c *= grad(cm["gradient"]["maxGradient"], r[:, 4])
            fr = np.zeros(n)
            if uv["enabled"]:
                tx, ty = uv["tilesX"], uv["tilesY"]
                tiles = tx * ty if uv["animationType"] == 0 else tx
                f = (mm(uv["frameOverTime"], x, r[:, 7]) * uv.get("cycles", 1) % 1.0001) * tiles + mm(uv["startFrame"], x, r[:, 6])
                f = np.clip(f, 0, tiles - 0.001)
                if uv["animationType"] == 1:
                    row = np.floor(r[:, 6] * ty) if uv["randomRow"] else np.full(n, uv["rowIndex"])
                    f = row * tx + f
                fr = f
            rows.append(np.concatenate([np.full((n, 1), ts + t_offset), P["id"][:, None], (P["age"] - P["life"])[:, None] * 0 + P["life"][:, None],
                                        P["pos"], P["rot"], size, c, fr[:, None], r[:, 4:5]], 1))
        R = np.concatenate(rows) if rows else np.zeros((0, 18))
        return R, subs_out


def main():
    bundle_p, scene_p, out = sys.argv[1:4]
    toff = float(sys.argv[4]) if len(sys.argv) > 4 else 0.0
    skip = tuple(s for s in (sys.argv[5] if len(sys.argv) > 5 else "fx_dis_").split(",") if s)
    B = Bundle(bundle_p); S = json.load(open(scene_p))
    clips = []
    for path, tr in S["tracks"].items():
        if tr.get("cls") != "CustomControlTrack": continue
        for c in tr["clips"]:
            m = re.match(r"<GameObject (\S+)>", str(c["fields"].get("prefabGameObject")))
            if m and not m.group(1).startswith(skip): clips.append((c["start"], c["duration"], m.group(1), c["fields"]))
    clips.sort(key=lambda c: (c[0], c[2]))
    tex_names, meshes, systems = [], [], []
    mesh_idx = {}
    for start, dur, prefab, f in clips:
        off = np.array([f["offset"][k] for k in "xyz"])
        pids = B.prefab_systems(prefab)
        child = {s for p in pids for s in Sim(B, p, np.eye(4), None).subs}
        for p in pids:
            if p in child: continue
            go = B.T(p)["m_GameObject"]["m_PathID"]
            M = B.world(go); M[:3, 3] += off
            seed = (f.get("particleRandomSeed", 0) * 7919 + p) & 0xffffffff
            rng = np.random.default_rng(seed)
            sim = Sim(B, p, M, rng)
            d = sim.d; im = d["InitialModule"]
            # thin dense emitters (additive) to the live budget
            rate = float(mm(d["EmissionModule"]["rateOverTime"], 0.5, 0.5)); life = float(mm(im["startLifetime"], 0.5, 0.5))
            thin = min(1.0, BUDGET / max(rate * life, 1)) if rate * life > BUDGET else 1.0
            R, subs_out = sim.run(dur, thin=thin)
            name = B.T(go)["m_Name"]
            out_sys = [(p, go, M, R, thin)]
            for sp in sim.subs:                          # birth sub-emitters: one child run per parent particle
                tracks = {}
                for ts, ids, pos, vel in subs_out:
                    for i, pid_ in enumerate(ids): tracks.setdefault(pid_, []).append((ts, pos[i], vel[i]))
                rows = []
                for k, (pid_, tk) in enumerate(sorted(tracks.items())):
                    tt = np.array([a for a, _, _ in tk]); pp = np.array([b for _, b, _ in tk]); vv = np.array([c for _, _, c in tk])
                    cs = Sim(B, sp, M, np.random.default_rng(seed + 31 * k + 1))
                    lp = tt[0]
                    Rk, _ = cs.run(dur - max(lp, 0), prewarm_ok=False, emit_at=(tt - lp, pp, vv), thin=thin, t_offset=lp)
                    if len(Rk): Rk[:, 1] += (k + 1) * 1e6; rows.append(Rk)
                if rows: out_sys.append((sp, B.T(sp)["m_GameObject"]["m_PathID"], M, np.concatenate(rows), thin))
            for sp, sgo, SM, R, th in out_sys:
                systems.append(pack_system(B, sp, sgo, SM, R, th, start + toff, dur, tex_names, meshes, mesh_idx, prefab))
    systems = [s for s in systems if s]
    write(out, B, tex_names, meshes, systems)


def material(B, go):
    r = B.comp(go, "ParticleSystemRenderer"); rd = B.T(r)
    mp = rd["m_Materials"][0]["m_PathID"] if rd["m_Materials"] else 0
    if mp not in B.objs: return rd, None
    return rd, B.T(mp)


def pack_system(B, pid, go, M, R, thin, t0, dur, tex_names, meshes, mesh_idx, prefab):
    rd, md = material(B, go)
    if md is None or not rd.get("m_Enabled", 1) or not len(R): return None
    sp = md["m_SavedProperties"]; F = dict(sp["m_Floats"]); Cc = dict(sp["m_Colors"])
    tex = None
    for k, v in sp["m_TexEnvs"]:
        if k == "_MainTex" and v["m_Texture"]["m_PathID"] in B.objs: tex = v["m_Texture"]["m_PathID"]
    if tex is None: return None
    if tex not in tex_names: tex_names.append(tex)
    blend = 0 if F.get("_BlendDst", 1) == 1 else 1
    tint = col(Cc["_TintColor"]) if "_TintColor" in Cc else np.ones(4)
    if blend == 0 and thin < 1: tint = tint * np.array([1, 1, 1, 1 / thin])
    mode = rd["m_RenderMode"]; align = rd.get("m_RenderAlignment", 0); mesh = 0
    A = C @ M[:3, :3]                                # local -> arcade
    if mode == 4:
        mp = rd["m_Mesh"]["m_PathID"]
        if mp not in mesh_idx: mesh_idx[mp] = len(meshes); meshes.append(load_mesh(B, mp))
        mesh = mesh_idx[mp]
    elif mode == 0 and align in (1, 2): mode = 1
    elif mode not in (0, 2): mode = 0
    ax = A / np.maximum(np.linalg.norm(A, axis=0, keepdims=True), 1e-9)
    axisR, axisU = ax[:, 0], ax[:, 1]
    uv = B.T(pid)["UVModule"]; tx, ty = (uv["tilesX"], uv["tilesY"]) if uv["enabled"] else (1, 1)
    # R columns: ts, id, life, pos3, rot3, size3, rgba4, frame
    order = np.lexsort((R[:, 0], R[:, 1])); R = R[order]
    ids, first = np.unique(R[:, 1], return_index=True)
    bounds = list(first) + [len(R)]
    pos = (np.c_[R[:, 3:6], np.ones(len(R))] @ M.T)[:, :3] @ C.T
    scl = np.linalg.norm(M[:3, :3], axis=0)
    size = R[:, 9:12] * scl
    if mode == 4:
        rot = np.einsum("ij,njk->nik", C @ M[:3, :3] / scl, np.einsum("nij,jk->nik", euler(R[:, 6:9]), C.T))
        q = mat2quat(rot); size = size[:, [0, 2, 1]]
        same = R[1:, 1] == R[:-1, 1]
        sg = np.where(same & (np.sum(q[1:] * q[:-1], 1) < 0), -1.0, 1.0)
        q[1:] *= np.cumprod(sg)[:, None]
    else:
        q = np.c_[R[:, 8], np.zeros((len(R), 3))]
    K = np.c_[pos, q, size, R[:, 12:16], np.zeros(len(R)), R[:, 16]].astype(np.float32)
    # key decimation: largest stride whose linear interpolation stays within tolerance
    best = 1
    for k in (2, 3, 4, 6, 8, 12, 15):
        err = 0.0
        for a, b in zip(bounds[:-1:max(1, len(ids) // 300)], bounds[1::max(1, len(ids) // 300)]):
            seg = K[a:b]; n = len(seg)
            if n <= k: continue
            idx = np.r_[np.arange(0, n, k), n - 1]; idx = np.unique(idx)
            j = np.arange(n); lo = np.clip(np.searchsorted(idx, j, "right") - 1, 0, len(idx) - 2)
            w = ((j - idx[lo]) / np.maximum(idx[lo + 1] - idx[lo], 1))[:, None]
            interp = seg[idx[lo]] * (1 - w) + seg[idx[lo + 1]] * w
            e = np.abs(interp - seg)
            sc = np.maximum(seg[:, 7:10].max(1), 0.02)
            ch = ((e[:, 0:3].max(1) / sc).max() * 0.3, e[:, 3:7].max() * 2, e[:, 10:14].max() * 4,
                  (e[:, 7:10].max(1) / sc).max(), e[:, 15].max() * 0.5)
            err = max(err, *ch)
            if os.environ.get("PAR_DEBUG") and max(ch) > 0.25: print("   k", k, "pos rot col size frame", [round(float(c), 3) for c in ch])
        if err <= 0.25: best = k
        else: break
    parts, keys = [], []; nk = 0
    for a, b in zip(bounds[:-1], bounds[1:]):
        n = b - a; idx = np.unique(np.r_[np.arange(0, n, best), n - 1]) + a
        birth = R[a, 0]
        parts.append((birth + t0, R[b - 1, 0] - birth, nk, len(idx), R[a, 2], R[a, 17])); keys.append(K[idx]); nk += len(idx)
    keys = np.concatenate(keys)
    parts.sort(key=lambda p: p[0])
    name = B.T(go)["m_Name"]
    print("%-22s %-28s t %.2f+%.2f mode %d blend %d parts %6d keys %7d stride %d thin %.2f" % (prefab, name, t0, dur, mode, blend, len(parts), nk, best, thin))
    cm = B.T(pid)["ColorModule"]; xs = np.linspace(0, 1, 64)
    lut = np.ones((2, 64, 4))
    if cm["enabled"] and cm["gradient"]["minMaxState"] != 4:
        g = cm["gradient"]; m = g["minMaxState"]
        if m == 0: lut[:] = col(g["maxColor"])
        elif m == 1: lut[:] = grad(g["maxGradient"], xs)
        elif m == 2: lut[0] = col(g["minColor"]); lut[1] = col(g["maxColor"])
        else: lut[0] = grad(g["minGradient"], xs); lut[1] = grad(g["maxGradient"], xs)
    return dict(lut=lut, tex=tex_names.index(tex), blend=blend, mode=mode, mesh=mesh, tiles=(tx, ty), tint=tint, axisR=axisR,
                axisU=axisU, t0=t0, t1=t0 + dur, keyDt=best * REC * DT, maxLife=max(p[1] for p in parts), parts=parts, keys=keys)


def load_mesh(B, pid):
    txt = B.objs[pid].read().export()
    V, T, F = [], [], []
    for ln in txt.splitlines():
        p = ln.split()
        if not p: continue
        if p[0] == "v": V.append([float(x) for x in p[1:4]])
        elif p[0] == "vt": T.append([float(x) for x in p[1:3]])
        elif p[0] == "f": F.append([int(x.split("/")[0]) - 1 for x in p[1:4]])
    V = np.array(V); V[:, 0] *= -1                      # UnityPy's OBJ export mirrors X
    Va = V @ C.T; U = np.array(T) if T else np.zeros((len(V), 2))
    return Va, U, np.array(F).ravel()


def write(out, B, tex_names, meshes, systems):
    with open(out, "wb") as f:
        f.write(b"PPA1" + struct.pack("<I", len(tex_names)))
        for pid in tex_names:
            im = B.objs[pid].read().image.convert("RGBA").transpose(Image.FLIP_TOP_BOTTOM)
            f.write(struct.pack("<II", im.width, im.height) + im.tobytes())
        f.write(struct.pack("<I", len(meshes)))
        for V, U, I in meshes:
            f.write(struct.pack("<II", len(V), len(I)))
            f.write(np.c_[V, U].astype("<f4").tobytes()); f.write(I.astype("<u4").tobytes())
        f.write(struct.pack("<I", len(systems)))
        for s in systems:
            f.write(struct.pack("<8I", s["tex"], s["blend"], s["mode"], s["mesh"], s["tiles"][0], s["tiles"][1], len(s["parts"]), len(s["keys"])))
            f.write(struct.pack("<14f", *s["tint"], *s["axisR"], *s["axisU"], s["t0"], s["t1"], s["keyDt"], s["maxLife"]))
            f.write(s["lut"].astype("<f4").tobytes())
            f.write(b"".join(struct.pack("<2f2I2f", *p) for p in s["parts"]))
            f.write(s["keys"].astype("<f4").tobytes())
    print("wrote", out, os.path.getsize(out), "bytes", len(tex_names), "textures", len(meshes), "meshes", len(systems), "systems")


if __name__ == "__main__":
    main()
