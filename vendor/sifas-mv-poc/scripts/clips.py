"""List the timeline AnimationClips (dance + camera) with lengths. Usage: python -I clips.py <mv_dir>"""
import json, os, sys
import UnityPy

root = sys.argv[1]
man = json.load(open(os.path.join(root, "manifest.json")))
rows = []
for a in man["assets"]:
    if a["table"] != "live_timeline":
        continue
    env = UnityPy.load(os.path.join(root, a["file"]))
    for obj in env.objects:
        if obj.type.name != "AnimationClip":
            continue
        tt = obj.read_typetree()
        mc = tt.get("m_MuscleClip", {})
        start, stop = mc.get("m_StartTime", 0), mc.get("m_StopTime", 0)
        curves = sum(len(tt.get(k, []) or []) for k in
                     ("m_RotationCurves", "m_PositionCurves", "m_EulerCurves", "m_ScaleCurves", "m_FloatCurves"))
        humanoid = tt.get("m_ClipBindingConstant", {}).get("genericBindings")
        rows.append((tt["m_Name"], round(stop - start, 2), tt.get("m_SampleRate"),
                     len(humanoid or []), a["size"]))
for r in sorted(rows):
    print(f"{r[0]:45s} len={r[1]:>7}s rate={r[2]} bindings={r[3]}")
print(len(rows), "clips")
