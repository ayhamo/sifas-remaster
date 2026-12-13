"""B-native: SIFAS's own dance as the player evaluates it. Splits the player's motion_sifas_<mv>.bin (RigDump part B) into one
npz per member, laid out like the arcade side's motion_arcade_*.npz, with a JSON header next to it.
  python -I rigdump_motion.py <dump dir> <out dir> <arc_dance.py> <suits json: {"<mv>": {"<member id>": suit}}>"""
import ast, glob, json, os, sys
import numpy as np

DUMP, OUT, ARC, SUITS = sys.argv[1:5]
src = open(ARC, encoding="utf-8").read()
fn = next(n for n in ast.parse(src).body if isinstance(n, ast.FunctionDef) and n.name == "bone_map")
ns = {}; exec(compile(ast.Module(body=[fn], type_ignores=[]), ARC, "exec"), ns)
CANON = set(r[0] for r in ns["bone_map"]())
suits = json.load(open(SUITS))

for hp in sorted(glob.glob(os.path.join(DUMP, "motion_sifas_*.json"))):
    h = json.load(open(hp, encoding="utf-8")); mv = h["mv"]
    nb = [len(m["bones"]) for m in h["members"]]; per = sum(nb) * 10
    rec = np.dtype([("k", "<i4"), ("music_ms", "<i4"), ("t", "<f8"), ("v", "<f4", (per,))])
    raw = np.fromfile(hp.replace(".json", ".bin"), dtype=rec)
    assert raw.nbytes == os.path.getsize(hp.replace(".json", ".bin")), "record size mismatch"
    assert np.all(raw["music_ms"] % 100 == 0) and np.all(np.diff(raw["music_ms"]) == 100), "gap or step != 0.1 s"
    off = 0
    for m, n in zip(h["members"], nb):
        v = raw["v"][:, off * 10:(off + n) * 10].reshape(len(raw), n, 10); off += n
        q = v[..., 3:7]
        assert np.all(np.abs(np.linalg.norm(q, axis=-1) - 1) < 1e-3), "non-unit quaternion"
        cid = m["member_master_id"]; suit = suits.get(mv, {}).get(str(cid))
        name = "motion_sifas_%s_c%d" % (mv, cid)
        np.savez_compressed(os.path.join(OUT, name + ".npz"), k=raw["k"], music_ms=raw["music_ms"], director_time=raw["t"],
                            bones=np.array(m["bones"]), parents=np.array([p or "" for p in m["parents"]]),
                            canonical=np.array([b if b in CANON else "" for b in m["bones"]]),
                            pos=v[..., 0:3], quat=q, scale=v[..., 7:10])
        hdr = {"side": "sifas", "mv": mv, "member_master_id": cid, "sifas_position": m["sifas_position"], "prefab": m["prefab"], "suit": suit,
               "space": h["space"] + "; quaternions [x, y, z, w]",
               "source": "player -dumprig -rigparts B: the MV's own timeline animation on the member model as played (default suit, NodeScaling applied, swing bones simulated), Transform world values",
               "clock": "PlayableDirector time = music time; -record fixed 60 fps clock, one sample every 0.1 s (music_ms % 100 == 0), end of frame",
               "samples": int(len(raw)), "t_first_s": float(raw["t"][0]), "t_last_s": float(raw["t"][-1]),
               "bones_note": "every bone of every SkinnedMeshRenderer of the member plus its ancestors up to the model root, parents before children; canonical = exact bone_map() name or ''",
               "scale_note": "lossyScale (world) as Unity reports it; Move carries NodeScaling and the LiveMemberScaling clips",
               "arrays": {"k": "int32 [F]", "music_ms": "int32 [F]", "director_time": "float64 [F] s", "bones": "str [B]", "parents": "str [B] ('' = model root)",
                          "canonical": "str [B] ('' = none)", "pos": "float32 [F,B,3] world metres", "quat": "float32 [F,B,4] world xyzw",
                          "scale": "float32 [F,B,3] lossyScale"},
               "bones_count": n, "canonical_count": int(sum(b in CANON for b in m["bones"]))}
        json.dump(hdr, open(os.path.join(OUT, name + ".json"), "w"), indent=1)
        print(name, v.shape, "canonical", hdr["canonical_count"], "scale range", float(v[..., 7:10].min()), float(v[..., 7:10].max()))
