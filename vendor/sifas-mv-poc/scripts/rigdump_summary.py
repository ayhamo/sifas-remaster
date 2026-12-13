"""Summaries over the -dumprig outputs: LiveMemberScaling clips per MV (timeline) next to the measured Move scale in each
window, and the foot-joint heights used to cross-check the stage floor heights.
  python -I rigdump_summary.py <measure dir> <timeline json> [<timeline json> ...]
  -> scaling_clips_sifas.json and floor_vs_feet_sifas.json in <measure dir>"""
import json, os, sys
import numpy as np

OUT, TLS = sys.argv[1], sys.argv[2:]
scaling, feet = {"note": "Clips from the MV's own timeline (MemberScale group, LiveMemberScalingClip). Track MemberN = SIFAS "
                 "position N. measured_* = Move node localScale.y from positions_sifas_<mv>.npz, sampled every 0.1 s.", "mvs": {}}, \
                {"note": "foot_min_y = lowest world y of the LeftFoot/RightFoot/LeftToeBase/RightToeBase JOINTS (not the sole); "
                 "samples where the member is culled are left out. Per member and per 10 s window: 1st/5th/50th percentile.", "mvs": {}}
for tl in TLS:
    mv = os.path.basename(tl)[len("timeline_sifas_"):-len(".json")]
    t = json.load(open(tl, encoding="utf-8"))
    P = np.load(os.path.join(OUT, "positions_sifas_%s.npz" % mv))
    dt, sy, pos = P["director_time"], P["move_scale"][:, :, 1], list(P["position"])
    rows = []
    for tr in t["tracks"]:
        if tr["clip_type"] != "LiveMemberScalingClip": continue
        p = int(tr["track"].replace("Member", "")); j = pos.index(p)
        for c in tr["clips"]:
            w = (dt >= c["start"]) & (dt <= c["end"]); out = ~w
            rows.append({"track": tr["track"], "sifas_position": p, "member_master_id": int(P["member_master_id"][j]), "muted": tr["muted"],
                         "start": c["start"], "end": c["end"], "intensity": c.get("intensity"),
                         "measured_move_scale_y_range_in_window": [float(sy[w, j].min()), float(sy[w, j].max())] if w.any() else None,
                         "measured_move_scale_y_outside_windows": None})
    for r in rows:   # baseline = the member's scale outside all of its own clips
        j = pos.index(r["sifas_position"]); m = np.ones(len(dt), bool)
        for q in rows:
            if q["sifas_position"] == r["sifas_position"]: m &= ~((dt >= q["start"]) & (dt <= q["end"]))
        v = sy[m, j]; r["measured_move_scale_y_outside_windows"] = [float(v.min()), float(v.max())]
    scaling["mvs"][mv] = {"duration": t["duration"], "clips": rows,
                          "members_without_clips": [int(p) for p in pos if p not in {r["sifas_position"] for r in rows}]}
    fm, cu, hp = P["foot_min_y"], P["culled"], P["hips_pos"]
    mem = []
    for j, p in enumerate(pos):
        ok = (cu[:, j] == 0) & np.isfinite(fm[:, j]); win = []
        for a in np.arange(0, dt.max() + 10, 10):
            s = ok & (dt >= a) & (dt < a + 10)
            if s.sum() >= 5:
                v = fm[s, j]; win.append({"t": [float(a), float(a + 10)], "n": int(s.sum()), "p1": round(float(np.percentile(v, 1)), 4),
                                          "p5": round(float(np.percentile(v, 5)), 4), "p50": round(float(np.percentile(v, 50)), 4),
                                          "hips_xz_median": [round(float(np.median(hp[s, j, 0])), 3), round(float(np.median(hp[s, j, 2])), 3)]})
        v = fm[ok, j]
        mem.append({"sifas_position": int(p), "member_master_id": int(P["member_master_id"][j]), "n": int(ok.sum()),
                    "p1": round(float(np.percentile(v, 1)), 4), "p5": round(float(np.percentile(v, 5)), 4), "min": round(float(v.min()), 4),
                    "windows_10s": win})
    feet["mvs"][mv] = mem
json.dump(scaling, open(os.path.join(OUT, "scaling_clips_sifas.json"), "w"), indent=1)
json.dump(feet, open(os.path.join(OUT, "floor_vs_feet_sifas.json"), "w"), indent=1)
for mv, d in scaling["mvs"].items():
    for r in d["clips"]: print(mv, r["track"], r["start"], r["end"], r["intensity"], [round(x, 4) for x in r["measured_move_scale_y_range_in_window"]], [round(x, 4) for x in r["measured_move_scale_y_outside_windows"]])
for mv, mem in feet["mvs"].items():
    print(mv, "foot p1/min per position:", [(m["sifas_position"], m["p1"], m["min"]) for m in mem])
    lows = sorted(((w["p1"], m["sifas_position"], w["t"][0]) for m in mem for w in m["windows_10s"]))[:6]
    print("   lowest windows (p1, pos, t0):", lows)
