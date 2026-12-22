"""Arcade stage cues of one song -> stage.txt for the player (ArcStage.cs), for songs played on a borrowed SIFAS stage.
Args: <music 4-digit> <out dir> <SIFAS live id> [<place x> <place z> [<donor mv folder, e.g. 11060_1106003> [<arcade ids,> <SIFAS ids,>]]]
  arcade / SIFAS ids: the girls and the parts (cNN.arcd) they dance as, as given to arc_dance.py (hd_song.sh: Saint Snow on
  stand-in slots, 21,22 104,108); default the inventory lineup with arc_dance.py's own mapping
  place: the borrowed stage's arcade -> SIFAS offset, from the donor song's own placement fit (player log "[ARC] placement";
  stage 1001601 from Takaramonos: -0.017 2.454; place.txt). Always the donor's own offset, never a stage.txt place line:
  with a donor, the written z is moved so this song's arcade formation sits on the donor's SIFAS formation (arc_place.py;
  reads <out dir>/c*.arcd + offset.txt, /o/inventory.csv, the donor song's /o/songs/<music>/c*.arcd + offset.txt and its bgm)
Reads the song's timeline.pac (scene_stage records, btl.py), writes <out>/stage.txt:
  length <s>              song length (the arcade audio <out>/<music>.wav): the borrowed timeline is stretched to it
  gate <id> <t0> <t1> <w> gimmick gate on (record 299, sub 1), on the SIFAS timeline clock, w its show weight (GATE_W below)
  light <kind> <t0> <t1>  only for a song with no gate records (the newer songs: every Aqours / Saint Snow arcade song): a
                          span where that kind of stage light is on (sub 1), kind 201 light colour, 210 laser, 212 spotlight.
                          These songs drive their lights per group and per beat (records of ~0.5 s, one per bar or beat), so
                          the records of a kind are merged across gaps under LIGHT_GAP and spans under LIGHT_MIN dropped:
                          what is left is the on/off structure of the show, like the gates of the older songs
  lineup <id> ...         the SIFAS member ids (cNN.arcd) that dance this song; the player logs an error for a listed girl with
                          no cNN.arcd or a cNN.arcd of a girl not listed (ArcStage.cs)
  color <t0> <t1> <girl> <r> <g> <b>  no-gate songs only: the arcade's stage light colour (201 records) on that span, the girl's
                          arcade id and her s_imageColor (character_params.bin); white spans are not written (see below)
  spot <t0> <t1> <girl> <r> <g> <b>   no-gate songs only: the arcade's spotlight colour (212 records) on that span, her
                          s_imageColorSpotlight; same rules as color (see "Spot colour" below)
  hide <path> <alpha>     donor stage object hidden (0) or faded to that alpha share all song (path under MainStage; HIDE below, by the donor live_stage_id)
Clock: stage records are frame / 60 on the note-chart clock: arcade music t = frame / 60 + tick0, tick0 = the note chart's
music time of tick 0 (score_<music>_0N_*_ch1.scd header +0x14, ms; 0020: 5.549 s, the same value arc_face.py uses for the lip
clock). So SIFAS t = frame / 60 + tick0 - offsets.csv offset_s (arcade = SIFAS + offset_s, 0 for an arcade-only song).
Checked 2026-11-29 on frame-perfect captures of ll3_llasa.exe (notes/stage_clock/REPORT.md): the picture changes at the
201/210/212 record starts land at shift +tick0 (1430 +5.73 s for tick0 5.714, 1320 +3.75 / 3.769, 1900 +4.00 / 4.000), not at 0.
Before that fix every stage cue played tick0 early (1.2-7.6 s). The timeline agent's gate299.py found the same from the data:
the 299 gate records equal the scene_score ch3 gate notes, which ExtraEventController plays on the chart clock.
Gate meanings: each arcade stage switches its own gimmicks by gate (s_gimmick_datas gate2, all 36 stage/stNNN.pac dumped by
stage_fx/stage_dump.py into /o/stage_gimmicks.json). Only the 18 stages st001-st019 have gated gimmicks (the Aqours stages
st1xx have none: their songs use light records), and gate 0 is a laser on st001 but a fountain on st003, a light box on st005,
a fireFlower on st009. A song's stage is not fixed (catalog / inventory stage 0 = picked by the player), so a gate's weight
is its mean over those 18 stages (or the one stage the inventory names): per stage the strongest gimmick the gate opens,
laser (type 2) or firework (type 4, ef 5 fireFlower / 14, 25 hanabi / 53 hibana) 1.0, anything else (light boxes, spots,
props, other particles, monitors) 0.5, nothing 0 (review BS-03/BS-04). Every gate song uses gates 0-5 whatever its stage, and
most stages switch only some of them: on a fixed stage (0410 on st011: gates 3-5 only) the other gates weigh 0.
Gate records (299) and light records (201/210/212) come from two generations of the arcade data: of the 130 stock songs 74
have only gates, 55 only light records, 1290 both (stage_fx/per_song_stage_types.csv). light lines are written only when
there is no gate, so a song with gates gets the same stage.txt as before.
Env ARC_STAGE_OUT: write stage.txt there instead of <out dir> (the wav is still read from <out dir>)."""
import sys, os, struct, csv, wave, json
import numpy as np
sys.path.insert(0, "/tools"); sys.path.insert(0, "/bp"); sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from pac_list import parse_arc, unpack_cmp
import btl
import arc_place
import pac_syms

M, OUT, LIVE = sys.argv[1], sys.argv[2], sys.argv[3]
INV = list(csv.DictReader(open("/o/inventory.csv", encoding="utf-8")))
ROW = next((r for r in INV if int(r["music"]) == int(M)), None)
if ROW is None: sys.exit(f"music {M} not in /o/inventory.csv")
FIREWORK_EF = {5, 14, 25, 53}   # fireFlower, hanabi (st006/st012/st015), hanabi (st106), hibana sparks (st012)
def gate_weights():
    """{gate: weight}, see the docstring (Gate meanings)."""
    tab = json.load(open("/o/stage_gimmicks.json"))
    per = {}   # stage -> {gate: strongest gimmick weight}
    for st, t in tab.items():
        for g in t.get("gimmicks", []):
            if g["gate2"] < 0: continue
            w = 1.0 if g["type"] == 2 or (g["type"] == 4 and g["ef"] in FIREWORK_EF) else 0.5
            d = per.setdefault(st, {}); d[g["gate2"]] = max(d.get(g["gate2"], 0.0), w)
    fixed = "st%03d" % int(ROW["stage"] or 0)
    stages = [fixed] if fixed in per else sorted(per)
    gs = sorted({g for s in stages for g in per[s]})
    return {g: sum(per[s].get(g, 0.0) for s in stages) / len(stages) for g in gs}, stages
# donor stage objects to hide (alpha 0) or fade (alpha = share of their colour alpha kept), by live_stage_id (paths under MainStage)
HIDE = {
    # WBNW cloud bank (y 0.20-3.26 m) and ground fog: the arcade cameras sit lower and further out than SIFAS's, inside them
    # (user screenshots: 91320 at 0:16, 91220 at 0:02; measure/review/CLOUD_VFX.md). Faded to 10%, not hidden: the user liked a
    # trace of the clouds (2026-11-19). The ground fog is hidden: its shader (AS/SoftParticleBillboard, the game's own) ignores the
    # colour scale, and at full strength it alone whites out 91320 at 0:05. underdome + starfloor stay.
    1001501: [("Effect/fx_stg_so1060_01/root/cloud", 0.1), ("Effect/fx_stg_so1060_02/root/softParticle", 0)],
}
hide = []
if len(sys.argv) > 6:
    hide = HIDE.get(json.load(open(f"/slib/win/mvs/{sys.argv[6]}/manifest.json", encoding="utf-8"))["live_stage_id"], [])
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
pac = f"/g/live/{M}/{M}.pac.arcade"
if not os.path.exists(pac): pac = f"/g/live/{M}/{M}.pac"
tl = arc(arc(open(pac, "rb").read())["timeline.pac"][1])
aoff = {r["sifas_live"]: float(r["offset_s"]) for r in csv.DictReader(open("/o/audio/offsets.csv"))}.get(LIVE)
if aoff is None: sys.exit(f"no audio offset for {LIVE}")
def walk(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    if b[:4] == b"BMAR": b = b[8:]
    if b[:4] != b"ARC\0": return
    try: L = parse_arc(b)
    except AssertionError: return
    for t, n, o, s, h in L:
        p = b[o:o + s]
        if p[:4] == b"cmp\0": p = unpack_cmp(p)
        yield n, p
        yield from walk(p)
# tick0 (see Clock above): the difficulties may differ by a few ms (0200: 6713 / 6706); more than a frame apart is an error
T0 = sorted({struct.unpack_from("<i", p, 0x14)[0] for n, p in walk(open(pac, "rb").read())
             if n.startswith("score_%s_0" % M) and n.endswith("_ch1.scd") and p[:4] == b"Scor"})
if not T0: sys.exit(f"no note chart (score_{M}_0N_*_ch1.scd) for the stage clock")
if T0[-1] - T0[0] > 1000 / 60: sys.exit(f"note chart tick0 disagree {T0}")
tick0 = T0[len(T0) // 2] / 1000
# Gimmick on-time (stage light records 201-298, ll3.exe 13f8b0, hooked with notes/arcade_decomp/hook/lighttrace.cpp on 1430:
# threshold 179 ms, each start gets duration_us = (ms + 34) * 1000): a record's length counts only if it is longer than
# floor(ms(tpb / 4) / 1000 * 60) frames (ms of the first 16th note: 3cc060 on the chart's tempo sections, section 0 at 0 us),
# else 0; ms = int(frames / 60 * 1000) in float32; then + 34 ms. Gates (299) do not go through it.
def _thr(c):
    n, tpb = struct.unpack_from("<I", c, 8)[0], struct.unpack_from("<I", c, 0x10)[0]
    t2 = [struct.unpack_from("<HHIIIII", c, 0x40 + 32 * k)[2:4] for k in range(n)]
    t2 = [(tk, us) for (tk, us), k in zip(t2, range(n)) if struct.unpack_from("<H", c, 0x42 + 32 * k)[0] == 2]
    tick = tpb // 4; base = 0.0; sec = []
    for i, (tk, us) in enumerate(t2):
        sec.append((tk, base, us / tpb))
        if i + 1 < len(t2): base += (t2[i + 1][0] - tk) * us / tpb
    tk, bs, upt = [x for x in sec if x[0] <= tick][-1]
    ms = int(float(np.float32(np.float32(tick - tk) * np.float32(upt) + np.float32(bs))) / 1000 + 0.5)
    return int(np.floor(np.float32(np.float32(ms) / np.float32(1000.0) * np.float32(60.0))))
THR = sorted({_thr(p) for n, p in walk(open(pac, "rb").read())
              if n.startswith("score_%s_0" % M) and n.endswith("_ch1.scd") and p[:4] == b"Scor"})
if len(THR) != 1: sys.exit(f"note charts disagree on the light threshold {THR}")
THR = THR[0]
def on_end(s, d):   # SIFAS end time of a light record (frames s, d)
    ms = int(np.float32(np.float32(d) / np.float32(60.0) * np.float32(1000.0))) if d > THR else 0
    return s / 60 - aoff + (ms + 34) / 1000
aoff_arc = aoff                    # audio offset as read (header line)
aoff = aoff - tick0                # SIFAS t = frame / 60 - aoff from here on
gates = []; lrec = {201: [], 210: [], 212: []}
for name, (_, b) in tl.items():
    if "scene_stage" not in name: continue
    t = btl.parse(b)
    for tr in t["tracks"]:
        if str(tr["sub"]) != "1": continue
        for fl, ri in tr["pairs"]:
            if fl != 1: continue
            s, d, k, pay, _ = t["recs"][ri]
            if k == 299: gates.append((struct.unpack_from("<I", pay)[0], s / 60 - aoff, (s + d) / 60 - aoff))
            elif k in lrec: lrec[k].append((s / 60 - aoff, on_end(s, d)))
# Light spans (no-gate songs). Gaps between the merged records of a kind, 25 no-gate borrowed songs
# (notes/arcade_test/_lights_cmp/probe/gaps.py): 254 of 298 are under 2 s, at most one bar at these songs' tempos
# (beat flashes: lasers and spots switch per beat or bar); the rest run 2-60 s (the kind is off for a passage). So gaps
# under 2 s are merged. Spans under 2 s left after merging are single hits; the gate
# songs' gates are 2 s or longer in 97% of cases (554 of 570), so a section cut by a lone hit would be finer than any gate show.
LIGHT_GAP, LIGHT_MIN = 2.0, 2.0
lights = []
if not gates:
    for k, v in lrec.items():
        spans = []
        for a, e in sorted(v):
            if spans and a < spans[-1][1] + LIGHT_GAP: spans[-1][1] = max(spans[-1][1], e)
            else: spans.append([a, e])
        lights += [(k, a, e) for a, e in spans if e - a >= LIGHT_MIN]
def image_colors(sym="s_imageColor"):
    """character_params.bin s_imageColor (common.pac.arcade): u32 per arcade member id, bytes r g b a (ll3.exe FUN_1400bc5c0 loads
    it, FUN_140256ef0 reads the bytes in that order); sym s_imageColorSpotlight: the table the exe uses for spot gimmicks only
    (same as s_imageColor for Aqours, differs for μ's and Saint Snow 21 / 22: notes/arcade_test/stage_fx/bs07_212.md)"""
    for tag, name, p in pac_syms.walk(open("/g/common/common.pac.arcade", "rb").read()):
        if name.startswith("character_params"):
            doff, dsz = pac_syms.syms(p)[sym]
            return [tuple(p[doff + 4 * i: doff + 4 * i + 3]) for i in range(dsz // 4)]
    sys.exit(f"no character_params.bin {sym} in common.pac.arcade")
def centre_girl(arc_ids, lineup, length):
    """arcade id of the lineup's centre girl: the girl whose hips stay nearest the stage centre line (median |x| over the
    played song, <out>/c*.arcd hips track as arc_place.hips_z); code 1 in the light records is the player's own partner girl
    in the arcade (ll3.exe FUN_14013ebf0), the song's centre stands in for her (user 2026-11-24)"""
    off = float(open(f"{OUT}/offset.txt").read().split()[0]); best = None
    for a, s in zip(arc_ids, lineup):
        b = arc_place._rb(f"{OUT}/c{s:02d}.arcd")   # installed .arcd may be packed (szpack)
        ver, frames, fps = struct.unpack_from("<2if", b, 4); o = 12 + 16 + (24 if ver >= 4 else 0)
        nb, = struct.unpack_from("<i", b, o); o += 4
        for _ in range(nb):
            for _ in range(4): o += 1 + b[o]
            o += 12 + (12 if ver >= 3 else 0) + (4 if ver >= 5 else 0)
        xs = sorted(abs(struct.unpack_from("<f", b, o + 12 * i)[0]) for i in range(max(0, round(off * fps)), min(frames, round((off + length) * fps) + 1)))
        m = xs[len(xs) // 2] if xs else 1e9
        if best is None or m < best[0]: best = (m, a)
    return best[1]
wav = f"{OUT}/{M}.wav"
if not os.path.exists(wav): wav = f"{OUT}/{M}.hca"   # an installed song folder: the arcade stream (arc_place.wav_len reads its header)
length = arc_place.wav_len(wav)
place = None
if len(sys.argv) > 5:
    px, pz = sys.argv[4], float(sys.argv[5])
    if len(sys.argv) > 6:
        # centred on the donor's SIFAS formation, then clamped to its front-most / back-most spots (arc_place.py)
        zs = arc_place.hips_z(OUT, length)
        if not zs: sys.exit(f"no arcade hips for the song in {OUT}")
        dz = arc_place.donor_z(sys.argv[6], sys.argv[6].split("_")[0], pz, INV)
        z, zc, shift, cost, frontwins = arc_place.place_z(zs, dz)
        print(M, "place z: donor %.3f, SIFAS centroid %.3f back-most %.3f front-most %.3f; centred %.3f, depth shift %+.3f%s -> z %.3f"
              % (pz, dz[0], dz[1], dz[2], zc, shift, " (front and back cannot both hold: front wins)" if frontwins else "", z))
        pz = z
    place = "place %s %.3f\n" % (px, pz)
gw, gst = gate_weights() if gates else ({}, [])
# the girls who dance this song (inventory lineup, arcade ids 11-19 / 21-22 = SIFAS cNN 101-109 / 111-112, as arc_dance.py):
# one cNN.arcd each in the data folder, and no other (BS-15: the player hid any girl without a file, silently)
inv_ids = [int(a) for a in ROW["lineup"].split()]
if len(sys.argv) > 8:
    arc_ids, lineup = [int(a) for a in sys.argv[7].split(",")], [int(a) for a in sys.argv[8].split(",")]
    if sorted(arc_ids) != sorted(inv_ids) or len(lineup) != len(arc_ids): sys.exit(f"girls {arc_ids} as {lineup}, inventory lineup {inv_ids}")
else: lineup = [a + 90 if a > 10 else a for a in inv_ids]
arcd = sorted(int(f[1:-5]) for f in os.listdir(OUT) if f.startswith("c") and f.endswith(".arcd"))
if sorted(lineup) != arcd: sys.exit(f"lineup {sorted(lineup)} (inventory) but .arcd files {arcd} in {OUT}")
# Light colour (no-gate songs, BS-07 tier 2): the colour the arcade's 201 records give the stage lights, one per moment.
# 201 payload: [group 0-6][sub filter][colour code][0][f32 intensity]; the code goes through ll3.exe FUN_140255640: 0 white, 1 the
# player's partner girl (here the centre girl), 11-19 that Aqours girl, 20/21 -> 21/22 (Sarah, Leah). Groups are the arcade
# stage's light groups (no SIFAS counterpart), so per moment the code most groups show (ties: the lowest group), on the sub 1
# track. Captures (stage_fx/_cap, 2026-11-24): the arcade stage's back lights and haze take that colour (1320: Kanan green
# 0-23 s, Chika orange 26-33 s, Riko pink 33-38 s). White (0) = no colour statement: those spans are not written.
# Spot colour (212, same rules, `spot` lines): ll3.exe FUN_14013f8b0 switches the spot gimmicks of group 25 + p1 + 4 p0 (the
# arcade stage's moving heads, bank p0 0-1, head p1 0-3; none follows a girl). Payload p18 = colour pattern, p19.. = colour
# codes (FUN_1401404a0): pattern 1 one colour p19 (5049 of 5436 records); 2 one per head p19 + (sub-1); 4 heads cycle p19..p21;
# 6 heads cycle p19..p20. The donor's beam track shows one colour, so a 2 / 4 / 6 record gives each code it can reach one equal
# share of its vote (pattern 2: p19..p28, as far as the payload goes). Codes map as 201's; rgb from s_imageColorSpotlight.
# The player shows them on the donor's beam lights only (ArcStage.cs ArcSpots). Blink modes (p8 / p9 / p12) are not exported:
# the donor's beam tracks keep their own animation.
def spans_of(recs):
    """recs (start, end, unit, {code: share}) sorted by start -> [(t0, t1, code)]: per moment the code most units show (the
    latest record of a unit wins; ties to the lowest unit), white (0) left out, a colour's spans merged across gaps under
    LIGHT_GAP, spans under 0.5 s dropped"""
    cuts = sorted({x for r in recs for x in r[:2]})
    spans = []
    for a, e in zip(cuts, cuts[1:]):
        act = {}
        for s, d, g, c in recs:
            if s <= a < d: act[g] = c
        if not act: continue
        votes = {}
        for g in sorted(act):
            for c, w in act[g].items():
                v = votes.setdefault(c, [0.0, g]); v[0] += w; v[1] = min(v[1], g)
        mid = max(votes, key=lambda c: (round(votes[c][0], 6), -votes[c][1]))
        if mid == 0: continue   # white: no colour, and a short white flash does not split a colour span
        if spans and spans[-1][2] == mid and a - spans[-1][1] < LIGHT_GAP: spans[-1][1] = e
        else: spans.append([a, e, mid])
    return [(a, e, c) for a, e, c in spans if c and e - a >= 0.5]
colors = []; spots = []
if not gates and (lrec[201] or lrec[212]):
    if len(sys.argv) <= 8: arc_ids = inv_ids
    centre = centre_girl(arc_ids, lineup, length)
    table = image_colors(); stable = image_colors("s_imageColorSpotlight")
    muse = min(inv_ids) < 10   # group type 0 in FUN_140255640: codes 11-19 are girls 1-9
    code_id = lambda c: centre if c == 1 else c + 1 if c in (20, 21) and not muse else (c - 10 if muse else c) if 11 <= c <= 19 else 0
    def spot_codes(pay):
        n = {1: 1, 2: 10, 4: 3, 6: 2}.get(pay[18], 1)
        cs = [code_id(c) for c in pay[19:19 + n]] or [0]
        return {c: cs.count(c) / len(cs) for c in set(cs)}
    recs201, recs212 = [], []
    for name, (_, b) in tl.items():
        if "scene_stage" not in name: continue
        t = btl.parse(b)
        for tr in t["tracks"]:
            if str(tr["sub"]) != "1": continue
            for fl, ri in tr["pairs"]:
                if fl != 1: continue
                s, d, k, pay, _ = t["recs"][ri]
                if k == 201: recs201.append((s / 60 - aoff, on_end(s, d), pay[0], {code_id(pay[2]): 1.0}))
                elif k == 212 and len(pay) > 19: recs212.append((s / 60 - aoff, on_end(s, d), 4 * pay[0] + pay[1], spot_codes(pay)))
    colors = spans_of(sorted(recs201, key=lambda r: r[:3])); spots = spans_of(sorted(recs212, key=lambda r: r[:3]))
    print(M, "centre girl", centre, "colour spans", len(colors), "girls", sorted({c for _, _, c in colors}),
          "spot spans", len(spots), "girls", sorted({c for _, _, c in spots}))
with open(f"{os.environ.get('ARC_STAGE_OUT', OUT)}/stage.txt", "w") as f:
    f.write(f"# arc_stage.py {M}: arcade stage cues on the SIFAS timeline clock (audio offset {aoff_arc}, chart tick0 {tick0:.3f}, light threshold {THR} frames)\n")
    f.write("length %.3f\n" % length)
    if place: f.write(place)
    f.write("lineup %s\n" % " ".join(map(str, lineup)))
    for g, a, b in sorted(gates, key=lambda x: (x[1], x[0])): f.write("gate %d %.3f %.3f %.3g\n" % (g, a, b, gw.get(g, 0.0)))
    for k, a, b in sorted(lights, key=lambda x: (x[1], x[0])): f.write("light %d %.3f %.3f\n" % (k, a, b))
    for a, b, c in colors: f.write("color %.3f %.3f %d %d %d %d\n" % ((a, b, c) + table[c]))
    for a, b, c in spots: f.write("spot %.3f %.3f %d %d %d %d\n" % ((a, b, c) + stable[c]))
    for p, a in hide: f.write("hide %s %g\n" % (p, a))
print(M, "gates", len(gates), "weights", {g: round(w, 3) for g, w in gw.items()}, "over", len(gst), "stages", "lights", len(lights), "length %.2f" % length, "hide", len(hide))
