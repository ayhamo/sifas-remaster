"""Bake the SIFAS moving-head light beams (litB / litC bilcones) for the postfx hook (sifas_fxbake.py LIT.json).

Each bilcone is a quad under <lit>_NN_All/<lit>_NN_Yrot_Ani/<lit>_NN_Zrot_Ani, swung by clip_lit_<X>_so1060_0N (Animation
track, held after the clip ends) and turned around its own up axis toward the camera by AxisBillboard (RunAxisBillboardY:
x = cross(up, cam - pos), z = cross(x, up)); the hook does that turn per frame (group flag 1).
Colour (AS/Coloring/Transparent): palette(u, v) * _TintColor * tex, u = (floor(uv2.x * 256) * 0.99609375 + shift + 0.5) / 256,
v = -speed * clip-local time, from the Coloring/<lit>_All LiveColoringClip (tint Clear outside it).

Vertices are in the object's local space (arcade axes); keys are its full world transform W(t) in arcade space.

usage: python -I sifas_litbake.py MV_DIR CLIPS.json SCENE.json PROPS.json PROPS_TEX_DIR OUT.json
"""
import UnityPy, glob, json, math, os, sys
import numpy as np
from PIL import Image

mv, clips_p, scene_p, props_p, tex_dir, out_p = sys.argv[1:7]
env = UnityPy.load(glob.glob(mv + "/stage_effect/*")[0]); objs = {o.path_id: o for o in env.objects}
tt = {}


def T(p):
    if p not in tt:
        tt[p] = objs[p].read_typetree()
    return tt[p]


trs_by_path = {}
for o in env.objects:
    if o.type.name != "Transform":
        continue
    names = []; p = o.path_id
    while p:
        dd = T(p); names.append(T(dd["m_GameObject"]["m_PathID"])["m_Name"]); p = dd["m_Father"]["m_PathID"]
    trs_by_path["/".join(reversed(names))] = o.path_id


def quat_m(x, y, z, w):
    return np.array([[1-2*(y*y+z*z), 2*(x*y-z*w), 2*(x*z+y*w)], [2*(x*y+z*w), 1-2*(x*x+z*z), 2*(y*z-x*w)],
                     [2*(x*z-y*w), 2*(y*z+x*w), 1-2*(x*x+y*y)]])


def euler_m(ex, ey, ez):           # Unity Quaternion.Euler: Z, then X, then Y
    a, b, c = (math.radians(v) for v in (ex, ey, ez))
    rx = np.array([[1, 0, 0], [0, math.cos(a), -math.sin(a)], [0, math.sin(a), math.cos(a)]])
    ry = np.array([[math.cos(b), 0, math.sin(b)], [0, 1, 0], [-math.sin(b), 0, math.cos(b)]])
    rz = np.array([[math.cos(c), -math.sin(c), 0], [math.sin(c), math.cos(c), 0], [0, 0, 1]])
    return ry @ rx @ rz


def local(d, ov):
    s = d["m_LocalScale"]; r = d["m_LocalRotation"]; p = d["m_LocalPosition"]
    pos = ov.get("pos", [p["x"], p["y"], p["z"]]); sc = ov.get("scale", [s["x"], s["y"], s["z"]])
    R = euler_m(*ov["euler"]) if "euler" in ov else quat_m(r["x"], r["y"], r["z"], r["w"])
    M = np.eye(4); M[:3, :3] = R * np.array(sc); M[:3, 3] = pos
    return M


def world(path, ovs):
    pid = trs_by_path[path]; M = np.eye(4)
    while pid:
        d = T(pid); M = local(d, ovs.get(pid, {})) @ M; pid = d["m_Father"]["m_PathID"]
    return M


def sample(keys, t):
    ks = [(a, b) for a, b in keys if a > -1e30] or keys
    if t <= ks[0][0]:
        return ks[0][1]
    for (a, va), (b, vb) in zip(ks, ks[1:]):
        if t <= b:
            return va + (vb - va) * (t - a) / (b - a) if b > a else vb
    return ks[-1][1]


CLIPS = json.load(open(clips_p)); SCENE = json.load(open(scene_p)); P = json.load(open(props_p))
C = np.array([[-1.0, 0, 0], [0, 0, -1.0], [0, 1.0, 0]])


def arcade_trs(W):
    L = C @ W[:3, :3] @ C.T; t = C @ W[:3, 3]
    s = float(np.cbrt(max(np.linalg.det(L), 0.0)))
    R = L / s
    w = math.sqrt(max(0.0, 1 + R[0, 0] + R[1, 1] + R[2, 2])) / 2
    if w > 1e-3:
        q = [(R[2, 1] - R[1, 2]) / (4 * w), (R[0, 2] - R[2, 0]) / (4 * w), (R[1, 0] - R[0, 1]) / (4 * w), w]
    else:
        i = int(np.argmax([R[0, 0], R[1, 1], R[2, 2]])); j, k = (i + 1) % 3, (i + 2) % 3
        r = math.sqrt(max(0.0, 1 + R[i, i] - R[j, j] - R[k, k])) / 2
        q = [0.0] * 4; q[i] = r; q[j] = (R[j, i] + R[i, j]) / (4 * r); q[k] = (R[k, i] + R[i, k]) / (4 * r)
        q[3] = (R[k, j] - R[j, k]) / (4 * r)
    return [float(x) for x in t], [float(x) for x in q], s


def thin(keys, eps):
    out = [keys[0]]
    for k in range(1, len(keys) - 1):
        (ta, va), (tb, vb), (tc, vc) = out[-1], keys[k], keys[k + 1]
        f = (tb - ta) / (tc - ta)
        if any(abs(a + (c - a) * f - b) > eps for a, b, c in zip(va, vb, vc)):
            out.append(keys[k])
    out.append(keys[-1])
    return out


def track(suffix):
    hits = [t for p, t in SCENE["tracks"].items() if p.startswith("/StageEffect/Expert/") and p.endswith(suffix)]
    assert len(hits) == 1, (suffix, len(hits))
    return hits[0]["clips"]


def palette(name):
    a = np.asarray(Image.open(os.path.join(tex_dir, name + ".png")).convert("RGB"), dtype=float) / 255.0
    return a                                                  # rows top-down (PNG), 256 columns


def pal_sample(pal, u, v):
    """Bilinear, wrap: Unity v is bottom-up, PNG row y = (1 - v) * R - 0.5."""
    R, W = pal.shape[:2]
    x = (u * W - 0.5) % W; y = ((1.0 - v) * R - 0.5) % R
    x0, y0 = int(x), int(y); fx, fy = x - x0, y - y0; x1, y1 = (x0 + 1) % W, (y0 + 1) % R
    top = pal[y0, x0] * (1 - fx) + pal[y0, x1] * fx; bot = pal[y1, x0] * (1 - fx) + pal[y1, x1] * fx
    return top * (1 - fy) + bot * fy


RATE = 30
groups = []
for lit, mat in (("litB", "mat_lit_B_gen_add_02"), ("litC", "mat_lit_C_gen_add_06")):
    G = P[mat]
    anim = track("Animation/%s_All Animation Track" % lit)
    act = track("Animation/%s_All Activation Track" % lit)
    colc = track("Coloring/%s_All" % lit)
    pal = palette("tex_cpl_lit_%s_so1060_01" % lit[-1])
    t_on = act[0]["start"]; t_off = act[0]["start"] + act[0]["duration"]
    for oi, path in enumerate(G["objects"]):
        if not path.endswith("_bilcone"):
            continue                                          # lenz quads are inactive in every clip (held after)
        root = path[:path.index("/%s_All/" % lit) + len(lit) + 5]       # .../lit_01/litB_All
        W0 = world(path, {})
        Winv = np.linalg.inv(W0)
        vs = range(4 * oi, 4 * oi + 4)
        V = [[float(x) for x in C @ (Winv @ np.array(G["V"][i] + [1.0]))[:3]] for i in vs]
        U = [[G["U0"][i][0], 1.0 - G["U0"][i][1]] for i in vs]
        I = [x - 4 * oi for tri in G["I"][2 * (oi):2 * (oi) + 2] for x in tri] if all(
            4 * oi <= x < 4 * oi + 4 for tri in G["I"][2 * oi:2 * oi + 2] for x in tri) else None
        assert I is not None, path
        cid = math.floor(G["U1"][4 * oi][0] * 256)
        # node keys: the clips in order, each held until the next one starts
        keys = []; prev_q = None
        t = t_on
        while t <= t_off + 1e-6:
            cur = [c for c in anim if c["start"] <= t + 1e-6] or anim[:1]
            c = cur[-1]; name = c["fields"]["m_Clip"].split()[-1].rstrip(">")
            ct = min(max(t - c["start"], 0.0), CLIPS[name]["stop"])
            ov = {}
            for cv in CLIPS[name]["curves"]:
                if cv["attr"] != "euler":
                    continue
                pth = root + "/" + cv["path"]
                if pth in trs_by_path:
                    ov.setdefault(trs_by_path[pth], {}).setdefault("euler", [0.0, 0.0, 0.0])[cv["comp"]] = sample(cv["keys"], ct)
            tr, q, s = arcade_trs(world(path, ov))
            if prev_q is not None and sum(a * b for a, b in zip(q, prev_q)) < 0:
                q = [-x for x in q]
            prev_q = q
            keys.append((round(t, 4), tr, q, s))
            t += 1.0 / RATE
        kT = thin([(t, tr) for t, tr, q, s in keys], 1e-4)
        kR = thin([(t, q) for t, tr, q, s in keys], 1e-4)
        kS = thin([(t, [s] * 3) for t, tr, q, s in keys], 1e-4)
        # colour keys at 60 Hz inside the Coloring clips, 0 outside
        col = []
        for c in colc:
            f = c["fields"]; tint = np.array([f["tintColor"][k] for k in "rgb"]) * f["tintColor"]["a"]
            u = (cid * 0.99609375 + f["shift"] + 0.5) / 256.0
            n = int(c["duration"] * 60)
            for k in range(n + 1):
                lt = k / 60.0
                rgb = pal_sample(pal, u, -f["speed"] * lt) * tint
                col.append((round(c["start"] + lt, 4), [float(x) for x in rgb]))
            col.append((round(c["start"] + c["duration"] + 1e-3, 4), [0.0, 0.0, 0.0]))
        col = [(round(colc[0]["start"] - 1e-3, 4), [0.0, 0.0, 0.0])] + col
        col = thin(col, 1.5 / 255)
        vis = [(round(t_on, 4), 1.0), (round(t_off, 4), 0.0)]
        groups.append({"name": path.split("/")[-1], "V": V, "U": U, "I": I, "tex": "tex_grs_lit_gen_%s" % ("02" if lit == "litB" else "06"),
                       "flags": 1, "T": kT, "R": kR, "S": kS, "vis": vis, "col": col})
        print(groups[-1]["name"], "id", cid, "keys", len(kT), len(kR), len(kS), "col", len(col),
              "pos", [round(x, 2) for x in keys[0][1]], "s", round(keys[0][3], 3))
json.dump({"groups": groups}, open(out_p, "w"))
print("wrote", out_p, len(groups), "groups")
