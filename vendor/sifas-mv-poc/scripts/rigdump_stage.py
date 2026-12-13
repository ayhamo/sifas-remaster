"""Package part E: copies the player's stage dump as stage_sifas_<stage>.json and the offline floor rays as
floor_sifas_<stage>.json, and prints the floor height of every mesh that has hits over the member area.
  python -I rigdump_stage.py <out dir> <stage id>=<raw stage json> [...]"""
import json, os, shutil, sys
import numpy as np

OUT = sys.argv[1]
AREA = (-5.0, 5.0, -3.0, 4.0)            # x0, x1, z0, z1: where the 9 hips are over all three songs (positions_sifas_*)
summary = {"member_area_xz": AREA, "stages": {}}
for arg in sys.argv[2:]:
    sid, raw = arg.split("=", 1)
    shutil.copyfile(raw, os.path.join(OUT, "stage_sifas_%s.json" % sid))
    fl = raw.replace(".json", ".floor_offline.json")
    shutil.copyfile(fl, os.path.join(OUT, "floor_sifas_%s.json" % sid))
    rows = []
    for o in json.load(open(fl))["objects"]:
        if o.get("status") != "ok": continue
        ys = [c[2] for c in o["cells"] if AREA[0] <= c[0] <= AREA[1] and AREA[2] <= c[1] <= AREA[3]]
        if not ys: continue
        top = np.array([max([y for y in h if y <= 1.0], default=np.nan) for h in ys])   # highest surface at or below 1 m
        top = top[np.isfinite(top)]
        if not len(top): continue
        rows.append({"path": o["path"], "mesh": o["mesh"], "visible_frac": o.get("visible_frac"), "moved_max_m": o.get("moved_max_m"),
                     "cells_hit_in_area": int(len(top)), "cells_in_area": 41 * 29,
                     "y_min": round(float(top.min()), 4), "y_median": round(float(np.median(top)), 4), "y_max": round(float(top.max()), 4)})
    rows.sort(key=lambda r: -r["cells_hit_in_area"])
    summary["stages"][sid] = {"source_mv": json.load(open(raw))["mv"], "meshes_over_member_area": rows}
    print("==", sid)
    for r in rows[:12]: print("  %5d  y %.3f / %.3f / %.3f  vis %s  %s" % (r["cells_hit_in_area"], r["y_min"], r["y_median"], r["y_max"], r["visible_frac"], r["path"][-70:]))
json.dump(summary, open(os.path.join(OUT, "floor_summary_sifas.json"), "w"), indent=1)
