"""Export the UI AnimatorControllers + AnimationClips referenced by the exported screens as plain keyframe JSON.

The APK has only built (muscle) clips: curves live in m_MuscleClip.m_Clip (streamed Hermite keys, dense samples,
constants) and bindings are CRC32 hashes (path relative to the Animator, attribute = CRC32 of the property path).
Paths and attributes are resolved against the exported node trees (library/ui/export/<Screen>.json) and the field
names of the components in them; everything else is copied as it is in the data.

Writes library/ui/export/anim/<controller>.json:
  {name, defaultState, layers:[{name, states:[{name, clip, speed, loop, writeDefaults}]}],
   clips:{<clip>: {sampleRate, start, stop, loop, wrap, curves:[{path, type, prop, keys:[[t, v, in, out], ...]}]}},
   unresolved:[...]}
  type: Transform | RectTransform | CanvasGroup | GameObject | Script:<Namespace.Class>
Run (throwaway container):
  MSYS_NO_PATHCONV=1 docker run --rm -v (__import__("os").environ["SIFAS_DEV"] + r"/vendor/sifas-mv-poc:/work") -w /work python:3.12-slim \
    bash -c "pip install -q UnityPy==1.25.4 TypeTreeGeneratorAPI && python -I scripts/uianim.py"
"""
import glob, json, math, os, struct, sys, zlib
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import uiexport as U

OUT = f"{U.OUT}/anim"
TYPES = {1: "GameObject", 4: "Transform", 224: "RectTransform", 225: "CanvasGroup", 114: "Script"}
TRANSFORM = {1: ("m_LocalPosition", "xyz"), 2: ("m_LocalRotation", "xyzw"), 3: ("m_LocalScale", "xyz"),
             4: ("localEulerAnglesRaw", "xyz")}
NATIVE_PROPS = ["m_IsActive", "m_Enabled", "m_Alpha", "m_Interactable", "m_BlocksRaycasts"] + \
    [f"{p}.{a}" for p in ("m_AnchoredPosition", "m_SizeDelta", "m_AnchorMin", "m_AnchorMax", "m_Pivot") for a in "xy"] + \
    [f"{p}.{a}" for p in ("m_LocalPosition", "m_LocalScale", "localEulerAnglesRaw", "m_LocalEulerAnglesHint") for a in "xyz"] + \
    [f"m_Color.{a}" for a in "rgba"] + ["m_FillAmount", "m_RaycastTarget"]


# ---------- capture controllers while the screens are walked ----------
seen = {}   # controller name -> ObjectReader
seen_clips = {}   # AnimationClip referenced directly by a script (AnimatorTrigger in/out clips) -> ObjectReader
_orig = U.conv_pptr
def _hook(ctx, p, sf):
    r = _orig(ctx, p, sf)
    if p and p.get("m_PathID"):
        fn, o = U.resolve(sf, p)
        if o is not None and o.type.name == "AnimatorController":
            seen.setdefault(o.peek_name(), o)
        if o is not None and o.type.name == "AnimationClip":
            seen_clips.setdefault(o.peek_name(), o)
    return r
U.conv_pptr = _hook


# ---------- name candidates from the exported trees ----------
def flat_keys(d, pre=""):
    if isinstance(d, dict):
        for k, v in d.items():
            yield pre + k
            if isinstance(v, dict) and not ("ref" in v or "ext" in v):
                yield from flat_keys(v, pre + k + ".")


def subtree_names(node, rel, paths, props):
    paths[zlib.crc32(rel.encode())] = rel
    for c in node.get("comps", []):
        raw = c.get("raw") or {}
        for k in flat_keys(raw):
            props[zlib.crc32(k.encode())] = k
        if c.get("t") == "Image" or c.get("t") == "Text" or c.get("t") == "RawImage":
            pass
    for ch in node.get("children", []):
        subtree_names(ch, (rel + "/" if rel else "") + ch.get("name", ""), paths, props)


def animator_nodes(node, out):
    for c in node.get("comps", []):
        if c.get("t") == "Other" and c.get("type") == "Animator":
            ext = ((c.get("raw") or {}).get("m_Controller") or {}).get("ext", "")
            if ext.startswith("AnimatorController "):
                out.append((ext.split(" ", 1)[1], node))
        for v in (c.get("raw") or {}).values():
            if isinstance(v, dict) and str(v.get("ext", "")).startswith("AnimationClip "):
                out.append(("clip:" + v["ext"].split(" ", 1)[1], node))
    for ch in node.get("children", []):
        animator_nodes(ch, out)


# ---------- clip decoding ----------
def streamed_frames(words):
    b = struct.pack(f"<{len(words)}I", *words)
    pos, frames = 0, []
    while pos < len(b):
        t, n = struct.unpack_from("<fi", b, pos); pos += 8
        keys = []
        for _ in range(n):
            idx = struct.unpack_from("<i", b, pos)[0]
            co = struct.unpack_from("<4f", b, pos + 4); pos += 20
            keys.append((idx, co))
        frames.append((t, keys))
    return frames


def next_in_slope(co, dx, rhs_value):
    """AssetStudio StreamedCurveKey.CalculateNextInSlope: in-slope of the next key from this key's cubic."""
    if co[0] == 0 and co[1] == 0 and co[2] == 0:
        return math.inf                                  # stepped
    dx = max(dx, 0.0001)
    dy = rhs_value - co[3]
    length = 1.0 / (dx * dx)
    d1 = co[2] * dx
    d2 = dy + dy + dy - d1 - d1 - co[1] / length
    return d2 / dx


def decode_curves(clip):
    mc = clip["m_MuscleClip"]["m_Clip"]["data"]
    curves = {}                                          # curve index -> [[t, v, in, out]]
    sc = mc["m_StreamedClip"]
    last = {}                                            # curve index -> (time, coeff, keylist index)
    for t, keys in streamed_frames(sc["data"]):
        for idx, co in keys:
            lst = curves.setdefault(idx, [])
            in_s = 0.0
            if idx in last and math.isfinite(last[idx][0]) and last[idx][0] >= clip["m_MuscleClip"]["m_StartTime"] - 1e-4:   # not from the leading sentinel frame
                pt, pco = last[idx]
                in_s = next_in_slope(pco, t - pt, co[3])
            lst.append([t, co[3], in_s, co[2]])
            last[idx] = (t, co)
    base = sc["curveCount"]
    dc = mc["m_DenseClip"]
    n, fc, sr, bt, arr = dc["m_CurveCount"], dc["m_FrameCount"], dc["m_SampleRate"], dc["m_BeginTime"], dc["m_SampleArray"]
    for ci in range(n):
        ks = []
        for f in range(fc):
            ks.append([bt + f / sr, arr[f * n + ci], None, None])
        for i, k in enumerate(ks):                       # linear between samples
            k[2] = (k[1] - ks[i - 1][1]) * sr if i > 0 else 0.0
            k[3] = (ks[i + 1][1] - k[1]) * sr if i + 1 < len(ks) else 0.0
        curves[base + ci] = ks
    base += n
    stop = clip["m_MuscleClip"]["m_StopTime"]; start = clip["m_MuscleClip"]["m_StartTime"]
    for ci, v in enumerate(mc["m_ConstantClip"]["data"]):
        curves[base + ci] = [[start, v, 0.0, 0.0], [stop, v, 0.0, 0.0]]
    # drop the streamed sentinel frames Unity writes outside [start, stop] (time < start or > stop)
    for k in curves:
        ks = [x for x in curves[k] if start - 1e-4 <= x[0] <= stop + 1e-4]
        curves[k] = ks or curves[k][:1]
    return curves


def jkeys(ks):
    """JSON has no Infinity: stepped tangents are written as the strings \"Inf\" / \"-Inf\"."""
    f = lambda x: x if math.isfinite(x) else ("Inf" if x > 0 else "-Inf")
    return [[f(v) for v in k] for k in ks]


def script_name(sf, p):
    fn, so = U.resolve(sf, p)
    if so is None:
        return None
    if so.type.name == "MonoScript":
        d = U.tt(so)
        return (d.get("m_Namespace") + "." if d.get("m_Namespace") else "") + d.get("m_ClassName", "")
    return f"<{so.type.name}>"


def export_clip(clo, paths, props, unresolved):
    cd = U.tt(clo)
    curves = decode_curves(cd)
    out = []
    idx = 0
    for b in cd["m_ClipBindingConstant"]["genericBindings"]:
        tid, attr = b["typeID"], b["attribute"]
        path = paths.get(b["path"])
        if path is None:
            unresolved.append(f"{clo.peek_name()}: path hash {b['path']}")
        tname = TYPES.get(tid, f"type{tid}")
        if tid == 4:
            base, axes = TRANSFORM.get(attr, (f"attr{attr}", "xyz"))
            for a in axes:
                out.append({"path": path, "type": "Transform", "prop": f"{base}.{a}", "keys": jkeys(curves.get(idx, []))}); idx += 1
            continue
        prop = props.get(attr)
        if prop is None:
            unresolved.append(f"{clo.peek_name()}: attribute hash {attr} on {tname} {path}")
        if tid == 114:
            tname = "Script:" + (script_name(clo.assets_file, b["script"]) or "?")
        out.append({"path": path, "type": tname, "prop": prop, "pathHash": b["path"], "attrHash": attr,
                    "keys": jkeys(curves.get(idx, []))})
        idx += 1
    ev = [{"time": e["time"], "functionName": e["functionName"], "data": e["data"], "float": e["floatParameter"],
           "int": e["intParameter"]} for e in cd.get("m_Events", [])]
    m = cd["m_MuscleClip"]
    return {"sampleRate": cd["m_SampleRate"], "start": m["m_StartTime"], "stop": m["m_StopTime"],
            "loop": bool(m["m_LoopTime"]), "wrap": cd["m_WrapMode"], "curves": out, "events": ev}


def clip_of_state(st, clips):
    for bt in st["m_BlendTreeConstantArray"]:
        for nd in bt["data"]["m_NodeArray"]:
            cid = nd["data"]["m_ClipID"]
            if 0 <= cid < len(clips):
                return clips[cid]
    return None


def trans(t, tos):
    d = t["data"]
    return {"dest": d["m_DestinationState"], "duration": d["m_TransitionDuration"], "offset": d["m_TransitionOffset"],
            "exitTime": d["m_ExitTime"], "hasExitTime": d["m_HasExitTime"], "fixedDuration": d["m_HasFixedDuration"],
            "interruption": d["m_InterruptionSource"], "orderedInterruption": d["m_OrderedInterruption"],
            "canToSelf": d["m_CanTransitionToSelf"],
            "conditions": [{"mode": c["data"]["m_ConditionMode"], "param": tos.get(c["data"]["m_EventID"], str(c["data"]["m_EventID"])),
                            "threshold": c["data"]["m_EventThreshold"]} for c in d["m_ConditionConstantArray"]]}


def export_controller(name, co, paths, props):
    c = U.tt(co)
    tos = {k: v for k, v in c["m_TOS"]}
    clip_objs = [U.resolve(co.assets_file, p)[1] for p in c["m_AnimationClips"]]
    clip_names = [o.peek_name() for o in clip_objs]
    unresolved = []
    clips = {}
    for o in clip_objs:
        if o.peek_name() not in clips:
            clips[o.peek_name()] = export_clip(o, paths, props, unresolved)
    ctrl = c["m_Controller"]
    layers = []
    for L in ctrl["m_LayerArray"]:
        ld = L["data"]
        sm = ctrl["m_StateMachineArray"][ld["m_StateMachineIndex"]]["data"]
        states = []
        for s in sm["m_StateConstantArray"]:
            sd = s["data"]
            states.append({"name": tos.get(sd["m_NameID"], str(sd["m_NameID"])), "clip": clip_of_state(sd, clip_names),
                           "speed": sd["m_Speed"], "loop": sd["m_Loop"], "writeDefaults": sd["m_WriteDefaultValues"],
                           "transitions": [trans(t, tos) for t in sd["m_TransitionConstantArray"]]})
        layers.append({"name": tos.get(ld["m_Binding"], ""), "defaultState": sm["m_DefaultState"], "states": states,
                       "anyTransitions": [trans(t, tos) for t in sm["m_AnyStateTransitionConstantArray"]],
                       "defaultWeight": ld["m_DefaultWeight"]})
    params = [{"name": tos.get(v["m_ID"], str(v["m_ID"])), "type": v["m_Type"]} for v in ctrl["m_Values"]["data"]["m_ValueArray"]]
    return {"name": name, "layers": layers, "parameters": params, "clips": clips, "unresolved": sorted(set(unresolved))}


def main():
    for name, res in U.PREFABS + U.SCENES:
        U.CUR["screen"] = name
        (U.export_scene if res.startswith("level") else U.export_prefab)(name, res)
    # candidates per controller from every place it is used
    cand = {}
    for f in glob.glob(f"{U.OUT}/*.json"):
        j = json.load(open(f, encoding="utf-8"))
        if not isinstance(j, dict) or "root" not in j:
            continue
        found = []
        allp = {}
        for r in [j["root"]] + [e["root"] for e in j.get("extraRoots", [])]:
            animator_nodes(r, found)
            subtree_names(r, "", {}, allp)
        for cname, node in found:
            paths, props = cand.setdefault(cname, ({}, {zlib.crc32(p.encode()): p for p in NATIVE_PROPS}))
            subtree_names(node, "", paths, props)
            for k, v in allp.items():
                props.setdefault(k, v)
    os.makedirs(OUT, exist_ok=True)
    for cname, clo in sorted(seen_clips.items()):
        paths, props = cand.get("clip:" + cname, ({0: ""}, {zlib.crc32(p.encode()): p for p in NATIVE_PROPS}))
        unres = []
        r = {"name": cname, "clip": export_clip(clo, paths, props, unres), "unresolved": sorted(set(unres))}
        json.dump(r, open(f"{OUT}/clip_{cname}.json", "w", encoding="utf-8"), indent=1)
        print("clip", cname, "curves", [(c["path"], c["type"], c["prop"]) for c in r["clip"]["curves"]], "unresolved", r["unresolved"][:4])
    for cname, co in sorted(seen.items()):
        paths, props = cand.get(cname, ({0: ""}, {zlib.crc32(p.encode()): p for p in NATIVE_PROPS}))
        r = export_controller(cname, co, paths, props)
        json.dump(r, open(f"{OUT}/{cname}.json", "w", encoding="utf-8"), indent=1)
        print(cname, "states", [s["name"] for L in r["layers"] for s in L["states"]], "params", [p["name"] for p in r["parameters"]],
              "unresolved", len(r["unresolved"]), r["unresolved"][:4])


if __name__ == "__main__":
    main()
