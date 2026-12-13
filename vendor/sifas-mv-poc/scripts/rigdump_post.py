"""Post-process the player's -dumprig output (RigDump.cs) into the measurement files of
sifas-remaster-poc notes/arcade_test/measure/SPEC.md (SIFAS side). Run in docker python with numpy:
  python -I rigdump_post.py <raw dir> <out dir> <arc_dance.py> <mvs dir> <suits.json>
raw dir layout: full_<mv>/ (rest_*, header_*, camera_*.csv, positions_*.csv, stage_*, timeline_*, shot_*),
                suit_<tag>/ (rest_* of the extra suits).
Nothing is converted between spaces: Unity left-handed Y-up, metres, quaternions [x, y, z, w]."""
import ast, csv, glob, json, math, os, sys
import numpy as np

RAW, OUT, ARC, MVS, SUITS = sys.argv[1:6]
os.makedirs(OUT, exist_ok=True)

# ---- canonical names: bone_map() column 1, taken from the remaster source itself (exact match only) ----
src = open(ARC, encoding="utf-8").read()
fn = next(n for n in ast.parse(src).body if isinstance(n, ast.FunctionDef) and n.name == "bone_map")
ns = {}; exec(compile(ast.Module(body=[fn], type_ignores=[]), ARC, "exec"), ns)
CANON = [r[0] for r in ns["bone_map"]()]
CANON_SET = set(CANON)

def mat(m): return np.array(m["matrix"], dtype=np.float64).reshape(4, 4)   # row-major as written by RigDump.Raw

def rot_of(M):
    R = M[:3, :3].copy()
    for i in range(3):
        n = np.linalg.norm(R[:, i]); R[:, i] /= n if n > 0 else 1
    return R

def ang(Ra, Rb):   # rotation angle between two rotation matrices, degrees (atan2 form: stable near 0)
    D = Ra.T @ Rb; c = (np.trace(D) - 1) / 2
    sn = np.linalg.norm([D[2, 1] - D[1, 2], D[0, 2] - D[2, 0], D[1, 0] - D[0, 1]]) / 2
    return math.degrees(math.atan2(sn, c))

def qang(q0, q1):   # angle between quaternions [x, y, z, w], degrees; atan2 form (acos of the dot loses ~0.03 deg on float32 input)
    q0 = q0 / np.linalg.norm(q0); q1 = q1 / np.linalg.norm(q1)
    w = q0[3] * q1[3] + q0[:3] @ q1[:3]
    v = q0[3] * q1[:3] - q1[3] * q0[:3] - np.cross(q0[:3], q1[:3])
    return math.degrees(2 * math.atan2(float(np.linalg.norm(v)), abs(float(w))))

def quat_from_R(R):
    t = np.trace(R)
    if t > 0:
        s = math.sqrt(t + 1) * 2; w = s / 4; x = (R[2, 1] - R[1, 2]) / s; y = (R[0, 2] - R[2, 0]) / s; z = (R[1, 0] - R[0, 1]) / s
    elif R[0, 0] > R[1, 1] and R[0, 0] > R[2, 2]:
        s = math.sqrt(1 + R[0, 0] - R[1, 1] - R[2, 2]) * 2; w = (R[2, 1] - R[1, 2]) / s; x = s / 4; y = (R[0, 1] + R[1, 0]) / s; z = (R[0, 2] + R[2, 0]) / s
    elif R[1, 1] > R[2, 2]:
        s = math.sqrt(1 + R[1, 1] - R[0, 0] - R[2, 2]) * 2; w = (R[0, 2] - R[2, 0]) / s; x = (R[0, 1] + R[1, 0]) / s; y = s / 4; z = (R[1, 2] + R[2, 1]) / s
    else:
        s = math.sqrt(1 + R[2, 2] - R[0, 0] - R[1, 1]) * 2; w = (R[1, 0] - R[0, 1]) / s; x = (R[0, 2] + R[2, 0]) / s; y = (R[1, 2] + R[2, 1]) / s; z = s / 4
    return [x, y, z, w]

def suit_of(mv, member_id):
    m = json.load(open(os.path.join(MVS, mv, "manifest.json")))
    return next(s["suit_id"] for s in m["suits"] if s["member_id"] == member_id)

# ---------------- A: rest pose ----------------
def rest_file(path, suit_id, mv_label):
    d = json.load(open(path, encoding="utf-8"))
    bones = d["bones"]; by = {b["name"]: b for b in bones}
    for b in bones:
        b["canonical"] = b["name"] if b["name"] in CANON_SET else None
    # derived lengths: |child local position| per bone, for both snapshots
    kids = {}
    for b in bones:
        if b["parent"] is not None: kids.setdefault(b["parent"], []).append(b)
    for b in bones:
        for snap in ("loaded", "prefab"):
            L = b.get("local_" + snap)
            if L is not None: b["length_to_parent_" + snap] = float(np.linalg.norm(L["position"]))
    def wpos(name, snap):
        b = by.get(name); return None if b is None or b.get("model_" + snap) is None else np.array(b["model_" + snap]["position"])
    derived = {}
    for snap in ("loaded", "prefab"):
        dd = {}
        for S in ("Left", "Right"):
            a, c = wpos(S + "HandIndex1", snap), wpos(S + "HandPinky1", snap)
            if a is not None and c is not None: dd[S + "HandWidth_Index1_Pinky1"] = float(np.linalg.norm(a - c))
            for fg in ("Thumb", "Index", "Middle", "Ring", "Pinky"):
                segs = []
                for k in (1, 2, 3):
                    p, q = wpos(S + "Hand" + fg + str(k), snap), wpos(S + "Hand" + fg + str(k + 1), snap)
                    segs.append(None if p is None or q is None else float(np.linalg.norm(q - p)))
                dd[S + "Hand" + fg + "_segments_1to4"] = segs
            for x, y in (("Arm", "ForeArm"), ("ForeArm", "Hand"), ("Hand", "HandMiddle1"), ("UpLeg", "Leg"), ("Leg", "Foot")):
                p, q = wpos(S + x, snap), wpos(S + y, snap)
                if p is not None and q is not None: dd[S + x + "_to_" + y] = float(np.linalg.norm(q - p))
        derived[snap] = dd
    # exact bind differences (recomputed from the raw matrices; RigDump's Quaternion.Angle rounds small angles to 0)
    bindsum = []
    for smr in d["skinned_meshes"]:
        for bd in smr["binds"]:
            if bd.get("bone") is None: continue
            B = mat(bd["bind_model"]); RB = rot_of(B)
            bd["canonical"] = bd["bone"] if bd["bone"] in CANON_SET else None
            for snap in ("loaded", "prefab"):
                b = by.get(bd["bone"])
                if b is None or b.get("model_" + snap) is None: continue
                M = mat(b["model_" + snap])
                bd["exact_" + snap] = {"dpos_m": float(np.linalg.norm(M[:3, 3] - B[:3, 3])), "drot_deg": ang(RB, rot_of(M)),
                                       "scale_ratio": (np.linalg.norm(M[:3, :3], axis=0) / np.linalg.norm(B[:3, :3], axis=0)).tolist()}
            bindsum.append((smr["mesh"], bd["bone"], bd.get("exact_loaded"), bd.get("exact_prefab")))
    hand = [x for x in bindsum if x[1] in CANON_SET and ("Hand" in x[1])]
    d["summary"] = {
        "canonical_matched": sorted(set(b["name"] for b in bones) & CANON_SET),
        "canonical_missing_in_sifas": sorted(CANON_SET - set(b["name"] for b in bones)),
        "bones_without_canonical": len([b for b in bones if b["canonical"] is None]),
        "derived": derived,
        "bind_vs_transforms_max": {snap: {"dpos_m": max((x[2 if snap == "loaded" else 3] or {"dpos_m": 0})["dpos_m"] for x in bindsum) if bindsum else None,
                                          "drot_deg": max((x[2 if snap == "loaded" else 3] or {"drot_deg": 0})["drot_deg"] for x in bindsum) if bindsum else None}
                                   for snap in ("loaded", "prefab")},
        "bind_vs_transforms_hand_bones_max": {snap: {"dpos_m": max((x[2 if snap == "loaded" else 3] or {"dpos_m": 0})["dpos_m"] for x in hand) if hand else None,
                                                     "drot_deg": max((x[2 if snap == "loaded" else 3] or {"drot_deg": 0})["drot_deg"] for x in hand) if hand else None}
                                              for snap in ("loaded", "prefab")},
    }
    d["suit_id"] = suit_id; d["mv"] = mv_label
    d["source"] += "; canonical names from " + os.path.basename(ARC) + " bone_map() column 1 (exact name match only)"
    return d

def write_json(name, obj):
    with open(os.path.join(OUT, name), "w", encoding="utf-8") as f: json.dump(obj, f, indent=1)

rest = {}   # (member_id, suit_id) -> data
for full in sorted(glob.glob(os.path.join(RAW, "full_*"))):
    mv = os.path.basename(full)[5:]
    for p in sorted(glob.glob(os.path.join(full, "rest_sifas_*.json"))):
        mid = int(os.path.basename(p).split("_")[2][1:])
        sid = suit_of(mv, mid)
        d = rest_file(p, sid, mv); rest[(mid, sid)] = d
        write_json("rest_sifas_c%d_%d.json" % (mid, sid), d)

# ---------------- A: does the suit change the skeleton? ----------------
THR_POS, THR_ROT, THR_SCL = 1e-5, 0.01, 1e-5   # metres, degrees, scale ratio: anything below is float noise
SUITS_J = json.load(open(SUITS))
extra = {}
for sd in sorted(glob.glob(os.path.join(RAW, "suit_*"))):
    for p in sorted(glob.glob(os.path.join(sd, "rest_sifas_*.json"))):
        d0 = json.load(open(p, encoding="utf-8"))
        hexs = d0["bundle_hex"]; mid = d0["member_master_id"]
        sid = next(int(k) for k, v in SUITS_J.items() if v["member_id"] == mid and v["model_hex"] == hexs)
        extra[(mid, sid)] = (p, os.path.basename(sd))
# a member with two default suits (Aqours: one per test MV) also gets the second default compared against the first
for mid in sorted(set(k[0] for k in rest)):
    keys = [k for k in rest if k[0] == mid]
    for k in keys[1:]:
        extra[k] = (glob.glob(os.path.join(RAW, "full_" + rest[k]["mv"], "rest_sifas_m%d_*.json" % mid))[0], "default of " + rest[k]["mv"])
diff_rows = []
for (mid, sid), (p, tag) in sorted(extra.items()):
    base = next(((k, v) for k, v in rest.items() if k[0] == mid), None)
    if base is None: continue
    d = rest_file(p, sid, tag); b0 = {b["name"]: b for b in base[1]["bones"]}; b1 = {b["name"]: b for b in d["bones"]}
    common = sorted(set(b0) & set(b1)); row = {"member_master_id": mid, "default_suit": base[0][1], "other_suit": sid,
                                               "bones_only_in_default": sorted(set(b0) - set(b1)), "bones_only_in_other": sorted(set(b1) - set(b0))}
    worst = {}
    for scope in ("canonical", "all_common"):
        names = [n for n in common if (n in CANON_SET or scope == "all_common")]
        mx = {"local_pos_m": (0, None), "local_rot_deg": (0, None), "local_scale": (0, None), "bind_pos_m": (0, None), "bind_rot_deg": (0, None)}
        for n in names:
            for snap in ("prefab",):
                L0, L1 = b0[n].get("local_" + snap), b1[n].get("local_" + snap)
                if L0 is None or L1 is None: continue
                dp = float(np.linalg.norm(np.array(L0["position"]) - np.array(L1["position"])))
                q0, q1 = np.array(L0["rotation"]), np.array(L1["rotation"]); dr = qang(q0, q1)
                ds = float(np.max(np.abs(np.array(L0["scale"]) - np.array(L1["scale"]))))
                for k, v in (("local_pos_m", dp), ("local_rot_deg", dr), ("local_scale", ds)):
                    if v > mx[k][0]: mx[k] = (v, n)
        def binds(dd):
            out = {}
            for smr in dd["skinned_meshes"]:
                if smr["mesh"] != "Body": continue
                for bd in smr["binds"]:
                    if bd.get("bone"): out[bd["bone"]] = mat(bd["bind_model"])
            return out
        B0, B1 = binds(base[1]), binds(d)
        for n in names:
            if n in B0 and n in B1:
                dp = float(np.linalg.norm(B0[n][:3, 3] - B1[n][:3, 3])); dr = ang(rot_of(B0[n]), rot_of(B1[n]))
                if dp > mx["bind_pos_m"][0]: mx["bind_pos_m"] = (dp, n)
                if dr > mx["bind_rot_deg"][0]: mx["bind_rot_deg"] = (dr, n)
        worst[scope] = {k: {"max": v[0], "bone": v[1]} for k, v in mx.items()}
    row["max_differences"] = worst
    c = worst["canonical"]
    row["differs_beyond_noise_canonical"] = (c["local_pos_m"]["max"] > THR_POS or c["local_rot_deg"]["max"] > THR_ROT or c["local_scale"]["max"] > THR_SCL
                                             or c["bind_pos_m"]["max"] > THR_POS or c["bind_rot_deg"]["max"] > THR_ROT)
    row["node_scaling_default"] = base[1]["node_scaling"]; row["node_scaling_other"] = d["node_scaling"]
    diff_rows.append(row)
    if row["differs_beyond_noise_canonical"]: write_json("rest_sifas_c%d_%d.json" % (mid, sid), d)
write_json("suit_skeleton_diff_sifas.json", {"compared": "default suit of the test MV vs 2 other local suits per member; prefab-stored local TRS of common bones and the Body mesh bindposes",
    "threshold": {"pos_m": THR_POS, "rot_deg": THR_ROT, "scale": THR_SCL}, "rows": diff_rows})

# ---------------- C / D: per-frame tables -> npz + JSON header ----------------
def table(path):
    with open(path, newline="") as f:
        r = csv.reader(f); head = next(r); rows = [[float(x) for x in row] for row in r]
    return head, np.array(rows, dtype=np.float64)

for full in sorted(glob.glob(os.path.join(RAW, "full_*"))):
    mv = os.path.basename(full)[5:]
    hdr = json.load(open(os.path.join(full, "header_sifas_%s.json" % mv)))
    cp = os.path.join(full, "camera_sifas_%s.csv" % mv)
    if os.path.exists(cp):
        h, a = table(cp); arr = {c: a[:, i] for i, c in enumerate(h)}
        out = {"k": arr["k"].astype(np.int32), "music_ms": arr["music_ms"].astype(np.int32), "director_time": arr["director_time"],
               "lens_pos": a[:, 3:6], "lens_rot": a[:, 6:10], "rig_pos": a[:, 10:13], "rig_rot": a[:, 13:17],
               "clip_fov_deg": arr["clip_fov"], "final_vfov_deg": arr["final_fov"], "aspect": arr["aspect"], "correction": arr["correction"],
               "pixel_wh": a[:, 21:23].astype(np.int32), "near_far": a[:, 23:25]}
        np.savez_compressed(os.path.join(OUT, "camera_sifas_%s.npz" % mv), **out)
        write_json("camera_sifas_%s.json" % mv, {"space": hdr["space"], "clock": hdr["clock"], "camera": hdr["camera"], "source": "player -dumprig, MV " + mv + " timeline camera (LiveCoreCameraWork + CameraAspectCorrector)",
            "look_at": "none: SIFAS camera clips animate position + Euler rotation + clipFov (no target point)",
            "frames": int(len(a)), "step_s": "1/60 (every rendered frame of the -record run)",
            "arrays": {k: list(v.shape) for k, v in out.items()},
            "notes": "lens = the Unity Camera (child 'Lens' of the clip-animated rig, turned 180 deg about Y); final_vfov_deg = Camera.fieldOfView after CameraAspectCorrector (window 1280x720, correction 1)"})
    pp = os.path.join(full, "positions_sifas_%s.csv" % mv)
    if os.path.exists(pp):
        h, a = table(pp); col = {c: i for i, c in enumerate(h)}
        poss = sorted(set(a[:, col["position"]].astype(int)))
        ks = sorted(set(a[:, col["k"]].astype(int)))
        T = len(ks); N = len(poss); kidx = {k: i for i, k in enumerate(ks)}; pidx = {p: i for i, p in enumerate(poss)}
        def blk(c0, n): z = np.full((T, N, n), np.nan); return z
        out = {nm: blk(0, n) for nm, n in (("slot_pos", 3), ("slot_rot", 4), ("model_pos", 3), ("model_rot", 4), ("hips_pos", 3), ("hips_rot", 4), ("move_scale", 3), ("move_lpos", 3))}
        culled = np.zeros((T, N), np.int8); foot = np.full((T, N), np.nan); tm = np.zeros(T); ms = np.zeros(T, np.int32)
        for row in a:
            i = kidx[int(row[col["k"]])]; j = pidx[int(row[col["position"]])]
            tm[i] = row[col["director_time"]]; ms[i] = int(row[col["music_ms"]])
            out["slot_pos"][i, j] = row[col["slot_px"]:col["slot_px"] + 3]; out["slot_rot"][i, j] = row[col["slot_qx"]:col["slot_qx"] + 4]
            out["model_pos"][i, j] = row[col["model_px"]:col["model_px"] + 3]; out["model_rot"][i, j] = row[col["model_qx"]:col["model_qx"] + 4]
            out["hips_pos"][i, j] = row[col["hips_px"]:col["hips_px"] + 3]; out["hips_rot"][i, j] = row[col["hips_qx"]:col["hips_qx"] + 4]
            out["move_scale"][i, j] = row[col["move_sx"]:col["move_sx"] + 3]; out["move_lpos"][i, j] = row[col["move_lpx"]:col["move_lpx"] + 3]
            culled[i, j] = int(row[col["culled"]]); foot[i, j] = row[col["foot_min_y"]]
        def yaw(q, axis):   # world direction of a local axis, projected on XZ: atan2(x, z) degrees (0 = +Z, 90 = +X)
            x, y, z, w = q[..., 0], q[..., 1], q[..., 2], q[..., 3]
            if axis == "z": vx, vz = 2 * (x * z + w * y), 1 - 2 * (x * x + y * y)
            else: vx, vz = 1 - 2 * (y * y + z * z), 2 * (x * z - w * y)
            return np.degrees(np.arctan2(vx, vz))
        out.update({"director_time": tm, "music_ms": ms, "position": np.array(poss, np.int32),
                    "member_master_id": np.array([next(m["member_master_id"] for m in hdr["members"] if m["sifas_position"] == p) for p in poss], np.int32),
                    "yaw_model_z_deg": yaw(out["model_rot"], "z"), "yaw_hips_z_deg": yaw(out["hips_rot"], "z"), "culled": culled, "foot_min_y": foot})
        np.savez_compressed(os.path.join(OUT, "positions_sifas_%s.npz" % mv), **out)
        write_json("positions_sifas_%s.json" % mv, {"space": hdr["space"], "clock": hdr["clock"], "members": hdr["members"], "source": "player -dumprig, MV " + mv + " timeline as played (no arcade dance)",
            "step_s": 0.1, "samples": T, "arrays": {k: list(v.shape) for k, v in out.items()},
            "notes": {"slot": "/EntryPoint/Live/Members/MemberN: the timeline's member binding", "model": "the instantiated prefab root under the slot",
                      "hips": "the 'Hips' bone", "move": "the 'Move' node (LiveCoreMemberNodeScaling height scale; the timeline's LiveMemberScaling drives it)",
                      "yaw": "atan2(x, z) of the local +Z axis in world, degrees; which local axis is 'forward' for Hips is checked in NOTES.md",
                      "culled": "1 = the game's LiveMemberCuller hides this member at that time (pose held by the clip)", "foot_min_y": "lowest of LeftFoot/RightFoot/LeftToeBase/RightToeBase world y"}})
print("ok", len(rest), "default rest files,", len(diff_rows), "suit comparisons")
