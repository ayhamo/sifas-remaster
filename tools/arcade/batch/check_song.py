"""Data checks for one exported song (step 1 gates) + offset.txt. Args: <music 4-digit> <SIFAS live id> [lineup arcade ids, comma]
Reads /o/songs/<music>/{export_report.json, face_check.json}, /o/audio/offsets.csv, /o/music_table.csv, /o/inventory.csv.
Writes /o/songs/<music>/offset.txt (dance clock = SIFAS timeline + music start frame / 60 + audio offset) and check.json:
a list of {check, status pass|warn|fail, value, limit}. Limits are first guesses tuned on 0020 (see PLAN.md)."""
import sys, json, csv, os
M, LIVE = sys.argv[1], sys.argv[2]
D = f"/o/songs/{M}"
rep = json.load(open(f"{D}/export_report.json"))
face = json.load(open(f"{D}/face_check.json")) if os.path.exists(f"{D}/face_check.json") else {}
aud = {r["sifas_live"]: r for r in csv.DictReader(open("/o/audio/offsets.csv"))}.get(LIVE)
lead = {int(r["music"]): float(r["leadin_frames"]) for r in csv.DictReader(open("/o/music_table.csv"))}
# Special versions (music >= 6000) have no record of their own; they play their base song's audio (music - 6000)
lead = lead.get(int(M), lead.get(int(M) - 6000) if int(M) >= 6000 else None)
inv = next((r for r in csv.DictReader(open("/o/inventory.csv", encoding="utf-8")) if int(r["music"]) == int(M)), None)
out = []
def gate(name, ok, value, limit, warn=False):
    out.append(dict(check=name, status="pass" if ok else ("warn" if warn else "fail"), value=value, limit=limit))

# optional arg 3: the exported lineup (arcade ids, comma) when it differs from the arcade catalog (1380 with Saint Snow, hd_song.sh)
lineup = [int(x) for x in sys.argv[3].split(",")] if len(sys.argv) > 3 else ([int(x) for x in inv["lineup"].split()] if inv else [])
members = {k: v for k, v in rep.items() if k[:1] == "c" and k[1:].isdigit()}
gate("every lineup member has a dance", len(members) == len(lineup) and not rep.get("no_dance"), len(members), len(lineup))
miss = rep.get("missing", []); twist = [m for m in miss if "_05" in m or "kata" in m]
gate("no unmapped main bones", len(miss) == len(twist), [m for m in miss if m not in twist], "none")
if twist: gate("arm twist bones present", False, twist, "none (missing = forearm twist not driven; 0020 Hanayo plays fine)", warn=True)
gate("56 bones per member", all(v["bones"] >= 54 for v in members.values()), sorted({v["bones"] for v in members.values()}), ">= 54")
frames = sorted({v["frames"] for v in members.values()})
# 0090: Hanayo's dance is 8240 frames, the others 9240. What matters is whether a dance runs out before the SIFAS MV ends
# (the player then holds the last frame): MV end on the dance clock = timeline duration (player.log) + offset, computed below.
import re
mv_dur = None
if os.path.exists(f"{D}/player.log"):
    mm = re.search(r"\[MV\] timeline \S+ duration=([0-9.]+)", open(f"{D}/player.log", errors="replace").read())
    if mm: mv_dur = float(mm.group(1))
if mv_dur is None and os.path.exists(f"{D}/{M}.wav"):   # arcade-only song: the song ends with the arcade audio
    import wave
    with wave.open(f"{D}/{M}.wav") as w: mv_dur = w.getnframes() / w.getframerate()
if len(frames) > 1 and mv_dur is None: gate("all members same length", False, frames, "1 value (no player.log duration to compare with)")
gate("hips stay near the floor", all(0.2 < v["hips_y_min_max"][0] and v["hips_y_min_max"][1] < 1.6 for v in members.values()),
     [v["hips_y_min_max"] for v in members.values()], "0.2..1.6 m", warn=True)
cam = rep.get("camera", {})
gate("camera present", bool(cam), cam.get("frames"), "> 0")
if cam and frames: gate("camera as long as the dance", abs(cam["frames"] - frames[0]) < 600, [cam["frames"], frames[0]], "within 10 s", warn=True)
gate("audio matched", aud is not None and float(aud["margin"]) >= 0.15, aud and {k: aud[k] for k in ("stream", "score", "margin")}, "margin >= 0.15")
gate("music start frame known", lead is not None and 200 < lead < 3000, lead, "200..3000 frames")
off = None
if os.path.exists(f"{D}/offset.txt"): os.remove(f"{D}/offset.txt")   # an older run's value must not outlive an unknown clock
if aud is not None and lead is not None:
    off = lead / 60.0 + float(aud["offset_s"])
    open(f"{D}/offset.txt", "w").write("%.3f\n" % off)
    gate("dance offset plausible", 5 < off < 40, round(off, 3), "5..40 s", warn=True)
    if mv_dur is not None and frames:
        short = round(mv_dur + off - frames[0] / 60.0, 2)   # seconds the shortest dance is missing before the MV ends
        gate("every dance lasts to the MV end", short <= 0, {"short_s": short, "frames": frames, "mv_end_frame": int((mv_dur + off) * 60)},
             "<= 0 s (< 2 s = warn: the last pose is held)", warn=short < 2)
tm_ok = False
if face:
    lag = face.get("lip_lag")
    gate("lip clock measured", isinstance(lag, float), lag, "number")
    if isinstance(lag, float):
        # 0020 and 1010 both measured ~1.917 s: the chart clock looks fixed, so agreeing with it counts as well as a clear vote
        # the lip clock differs per song (arc_face.py): what counts is that the chosen lag's 50 ms window clearly beats the
        # background. >= 2x passes, 1.5-2x is a warning (check the mouth sync by eye), below fails.
        bg = max(1, face.get("votes_50ms_median_elsewhere", 0))
        nosifas = "no SIFAS lips" in face.get("lag_source", "")   # arcade-only song: nothing to compare the mouths with
        if nosifas:
            gate("lip clock checked against SIFAS mouths", False, face.get("lag_source"), "no SIFAS song: chart header only", warn=True)
        elif "vote_peak_offset" in face:
            # the clock comes from the chart header; SIFAS's own mouths must agree: their vote peak within 0.12 s of it
            # (they lead the beat by 0.08..0.26 s per song) and clearly above the background
            po, pv = face["vote_peak_offset"], face["vote_peak_votes"]
            gate("lip clock agrees with SIFAS mouths", abs(po) <= 0.12 and pv >= 2 * bg,
                 {"lag": lag, "peak_offset_s": po, "peak_votes": pv, "background": bg},
                 "SIFAS vote peak within 0.12 s and >= 2x background (0.2 s / 1.5x = warn)", warn=abs(po) <= 0.2 and pv >= 1.5 * bg)
        else:
            cv = face.get("votes_50ms_chosen", 0)
            gate("lip clock clear", cv >= 2 * bg, {"lag": lag, "source": face.get("lag_source"), "votes_50ms": cv, "background": bg},
                 ">= 2x background votes within 50 ms (1.5x = warn)", warn=cv >= 1.5 * bg)
        gate("lip clock from the chart header", face.get("lag_source", "").startswith("chart header"),
             {"source": face.get("lag_source"), "tick0_ms": face.get("chart_tick0_ms")}, "one note-chart tick-0 value", warn=True)
        tm_ok = False
        if "track_match" in face:
            # who-sings-when check of the numbering. Only a CLEAR contradiction fails (own track at least 0.1 correlation
            # below another member outside its identical-track group); weak mismatches warn. 0020 warns here: SIFAS splits
            # Snow halation's lines differently from the arcade, and its numbering is confirmed by 52 arcade stills instead.
            tm = face["track_match"]; bad = {k: v for k, v in tm.items() if not v["ok"]}
            clear = {k: v for k, v in bad.items() if v["best_score"] - v["own"] > 0.1}
            groups = len({tuple(v["same_track"]) for v in tm.values()})
            tm_ok = not bad and groups >= 3
            gate("lip tracks numbered by character (who sings when, vs SIFAS)", not bad, bad or {"members": len(tm), "distinct_tracks": groups},
                 "every own track matches its member best (or a member with the identical track)", warn=not clear or M == "0020")
        if "same_vowel_hits" in face: gate("lip vowels match SIFAS", face["same_vowel_hits"] >= 0.2, face["same_vowel_hits"], ">= 0.20 (0020: 0.55, 1010: 0.24)", warn=True)
    odd = face.get("lip_subs_outside_lineup", []) + face.get("expr_subs_outside_lineup", [])
    # unit songs (3 girls): the arcade lets the player put ANY girl of the group in any position, so its face data carries a
    # track for every one of the 9 characters. Tracks for exactly the other girls of the group are expected there; the
    # numbering itself is checked by who-sings-when above. Anything else (a character outside the group, or a partial set)
    # still fails. (Batch 2026-11-17: 11 unit songs, all with exactly the complement.)
    chars = {c - 11 if c > 20 else (c - 10 if c > 10 else c) for c in lineup}; others = set(range(1, 10)) - chars   # c21/c22 Saint Snow = 10/11
    unit_extra = bool(odd) and len(lineup) < 9 and set(odd) == others
    gate("face tracks all belong to lineup characters", not odd or unit_extra, odd or None,
         "none, or exactly the group's other girls in a unit song (else tracks are not numbered by character)", warn=unit_extra)
    # expression tracks use the same character numbering as the lip tracks (both confirmed together on 0020 stills), so a
    # song whose lip numbering is confirmed by the data with >= 3 distinguishable tracks counts as verified too
    ev = face.get("expr_verified", False) or (face and tm_ok)
    gate("expression mapping verified", ev, {"rule": face.get("expr_rule"), "by": "0020 stills" if face.get("expr_verified") else "lip numbering check"},
         "arcade stills, or the lip numbering confirmed with >= 3 distinct tracks", warn=True)
else:
    gate("face exported", False, None, "face_check.json")
st = [g["status"] for g in out]
res = dict(music=M, sifas_live=LIVE, title=inv and inv["title"], offset=off and round(off, 3),
           result="fail" if "fail" in st else ("warn" if "warn" in st else "pass"), checks=out)
json.dump(res, open(f"{D}/check.json", "w"), indent=1)
print(res["result"].upper(), M, res["title"], "offset", res["offset"])
for g in out:
    if g["status"] != "pass": print("  ", g["status"], g["check"], g["value"], "| limit", g["limit"])
