"""Batch list for nomv_song.sh: every arcade song (not a Special: those are only another note chart of their base song)
with no SIFAS 3D MV, except Saint Snow (no SIFAS models), with a reliable audio stream (name score >= 0.8).
Donor stage: a ported song with exactly the same girls (its SIFAS MV then shows nobody extra); else the full-group stage
(Takaramonos 10046 for μ's, WATER BLUE NEW WORLD 11060 for Aqours), whose other girls the player hides (ArcDance, borrowed
stage). Girls with no SIFAS model (Saint Snow, ids 21/22, extra slots: ArcHd.AddSlots) do not count for the match.
Among several exact donors: the one whose formation spots fit the song's front-to-back depth best (arc_place.py cost: the
depth clamp it would need, 0 = the song's formation sits inside the donor members' spots once centred; 1370 on 11036 needed
1.08 m), then the lowest place.txt rms. A song not exported yet (no /o/songs/<music>/c*.arcd) is ranked by rms only.
Songs in /o/nomv_manual.txt (made by hand, e.g. the 0360 proof of concept) are left out. Placement from /o/place.txt (place_probe.sh). Writes /o/nomv_list.txt: <music> <donor mv> <x> <z> <live>."""
import csv, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import arc_place
inv = list(csv.DictReader(open("/o/inventory.csv", encoding="utf-8")))
sw = {l.split()[0]: l.split()[1] for l in open("/o/sweep_list.txt") if l.strip()}
pl = {l.split()[0]: l.split()[1:4] for l in open("/o/place.txt") if len(l.split()) >= 4}
sm = {int(r["music"]): r for r in csv.DictReader(open("/o/audio/music_stream_map.csv", encoding="utf-8"))}
def girls(r): return frozenset(g for g in r["lineup"].split() if int(g) < 20)   # girls with a SIFAS model
exact = {}
for r in inv:
    if r["sifas_live"] in sw and int(r["music"]) < 6000 and not r["sifas_live"].startswith("9"):
        exact.setdefault(girls(r), []).append(r["sifas_live"])
FULL = {"μ's": "10046", "Aqours": "11060"}
# songs made by hand (/o/nomv_manual.txt, one "<music> <reason>" per line): the batch leaves them alone
MANUAL = {int(l.split()[0]) for l in open("/o/nomv_manual.txt", encoding="utf-8") if l.strip() and not l.startswith("#")}
dz = {}
def cost(m, d):
    s = "/o/songs/%04d" % m
    if not os.path.exists(f"{s}/offset.txt") or not os.path.exists("%s/%04d.wav" % (s, m)): return 0.0
    zs = arc_place.hips_z(s, arc_place.wav_len("%s/%04d.wav" % (s, m)))
    if not zs: return 0.0
    if d not in dz: dz[d] = arc_place.donor_z(sw[d], d, float(pl[d][1]), inv)
    return arc_place.place_z(zs, dz[d])[3]
out, skip = [], []
for r in inv:
    m = int(r["music"])
    if m >= 6000 or r["sifas_3d"] == "True" or m in MANUAL: continue
    if r["group"] not in FULL: skip.append((m, r["title"], "no SIFAS models for " + r["group"])); continue
    s = sm.get(m)
    if not s or float(s["score"]) < 0.8: skip.append((m, r["title"], "audio stream unsure " + (s["cue"] + " " + s["score"] if s else "none"))); continue
    cands = [d for d in exact.get(girls(r), []) if d in pl]
    if len(cands) > 1:
        cs = {d: cost(m, d) for d in cands}
        cands.sort(key=lambda d: (round(cs[d], 3), float(pl[d][2])))
        print(m, "donors (depth cost m, rms):", " ".join("%s %.2f %s" % (d, cs[d], pl[d][2]) for d in cands))
    donor = cands[0] if cands else FULL[r["group"]]
    if donor not in pl: skip.append((m, r["title"], "no placement for donor " + donor)); continue
    out.append(f"{m} {sw[donor]} {pl[donor][0]} {pl[donor][1]} {90000 + m}")
open("/o/nomv_list.txt", "w").write("\n".join(out) + "\n")
print(len(out), "songs;", len(skip), "skipped:"); [print("  ", s) for s in skip]
