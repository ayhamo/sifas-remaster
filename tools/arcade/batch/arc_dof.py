"""Arcade DOF cues (far and near) of one song -> dofcue_<music>.txt for the player (ArcCam.LoadDof, guesswork review CM-05; the
older window format dof_<music>.txt is what players built before 2026-11-25 read, it is not written any more).
Args: <music 4-digit> <out dir>   (<out dir> holds the song's <music>.arcc: the cues are checked against its cut marks)
Reads the song's timeline.pac, scene_NNNN_000_default.btlb track kind 0 sub 1. ll3.exe (Ghidra, read-only; notes/arcade_decomp,
FUN_140142c30 = the scene-camera record switch, c/dof_record_switch_142c30.c; near setter c/dof_near_144280.c) handles:
  105 far DOF on:  FUN_140143ef0(cam, far start m, far full m, strength, duration, curve, on=1), payload 5 x f32 in that order
  107 near DOF on: FUN_140144280(cam, near full m, near start m, strength, duration, curve, on=1), the same payload layout; its
                   own state (from / current / target, time, duration, curve), interpolated like the far one (FUN_140144b50)
  109 DOF off:     far AND near strength -> 0 over duration (payload f32 #1), distances kept (case 0x6d calls both setters)
  110 far off:     far strength -> 0 over duration (case 0x6e: far setter only)
  111 near off:    near strength -> 0 over duration (case 0x6f: near setter only)
  106 auto-focus (2026-11-26): both setters on, distances from a member every frame (FUN_140142c30 case 0x6a, FUN_140143da0,
                   notes/arcade_decomp/c/dof_autofocus_143da0.c): payload i32 member (1-9 = c01-c09, 11-19 = c101-c109), f32 far a
                   offset, far b offset, far strength, near offset, near strength, duration, i32 curve
Near distances: the per-frame update FUN_140143680 writes near a, near b, near strength, far a, far b, far strength (6 floats)
for the DOF filter, whose clamps (FUN_140304270, mode 1) are near a >= 0.0001, near b > near a, far a > near b, far b > far a:
so near a (payload #1) is the near distance where the blur is full and near b (payload #2) where it ends.
The duration is in frames (the cues sit on 60 fps camera frames; 0020 f3005: 40 inside a 91-frame shot). The curve picks the
easing (FUN_1400c81f0 table 0x5984c0: 0 linear, 1 ease-in 1-cos, 2 ease-out sin, 3 ease-in-out).
Writes one line per cue, in frame order (camera clock); the far lines are the format players before the near DOF read:
  <frame> on <far start> <far full> <strength> <duration> <curve>
  <frame> off <duration>                      (109: far and near off)
  <frame> near <near full> <near start> <strength> <duration> <curve>
  <frame> nearoff <duration>                  (111)
  <frame> faroff <duration>                   (110)
  <frame> auto c<id> <far a off> <far b off> <far strength> <near off> <near strength> <duration> <curve>   (106; c0 = no such member)
  stage <near full> <near start> <near k> <far start> <far full> <far k>   (first line: the stage default DOF, below)
  <frame> focus <0|1> <value>                 (112, below)
  <frame> nearclip <m>                        (130: near clip plane = payload f32; 131: back to 0.1, FUN_140142270, case 0x82 / 0x83)
Stage default DOF (2026-11-29, notes/arcade_coverage/camera, REPORT row 3): FUN_14025f570 makes the stage's light_data.lgt
dofData the filter defaults (stage_dof.txt), FUN_140141c30 turns the filter on at song start; FUN_140143680 hands the filter, per
side, the record's distances while that side's record is on (0xf4f near / 0xf50 far) else the stage's, and strength = stage k
(its own interpolator, 0xe00 near / 0xe40 far) + record k, clamped 0..1. A setter call fades the stage k linearly over the cue's
duration to 0 (on) or back to the stage k (off), from the stage interpolator's previous target (143ef0 far, 144280 near).
Interest DOF (record 112, cases 0x70 of 142c30 / 1430f0): payload u8 on, f32 value; ctl+0xf4e = on, +0xf48 = value, then
FUN_140142000 resets all four DOF interpolators to the stage defaults and clears the record on flags. While on, FUN_140143680
does not advance the interpolators: fov >= 20 deg (s_camera_common_env_datas +0) gives the stage defaults, else from the distance
d of the camera .bmarc's Camera_Interest node to the eye (arc_dance.py writes it, <music>.arci) and s = min(1, (20 - fov) / (20 - 8))
x value: near (0, d - 1, 0.7 s), far (d + 1, d + 5, 0.7 s), strengths clamped 0..1. Cues 105-111 met while on are wiped by the
next 112 (its 142000 reset), so the player ignores them. Same-frame 112 and 105-111: written in the timeline's order.
Flare bands (records 100 / 101, 2026-11-30, notes/arcade_coverage/REPORT.md row 19): ll3::FlareMesh, a camera-locked textured quad.
  <frame> flare <id> <tex> <RRGGBBAA> <strength> <x> <y> <deg> <half w> <half h> <blend mode> <scale> <fade in>   (100)
  <frame> flareoff <id> <duration>             (101)
  flaretex <tex> <file.png>                     the texture of filter_tex.pac entry <tex> (common.pac.arcade), written next to the file
100 payload '<IIffffffiff' (case 100 of 142c30 / 1430f0): id, filter_tex index, strength, x, y, rotation deg, half width, half
height, blend index, scale, fade-in duration. The colour is the stage's (camera_env_datas.bin s_camera_stage_env_datas, row
stage id: the element with this flare id, else element 0; no row: ffffffff), so it needs the song's fixed stage like the stage DOF:
a song whose stage the player picks gets no flare lines. The blend index goes through DAT_140593790 {0, 4, 2, 3} to the draw's
blend mode (an index above 3 reads past that table: left out). 101 payload '<If': id, duration. Every stock song has the same two
records at frame 0 (id 0 top band additive 0.35, id 1 bottom band alpha 0.15, fade 0) and no 101.
A song with no DOF record, 112, 130 / 131, flare and no stage DOF gets no file (an old one is removed)."""
import sys, os, re, struct
sys.path.insert(0, "/tools"); sys.path.insert(0, "/bp")
from pac_list import parse_arc, unpack_cmp
import btl, json
import pac_syms

M, OUT = sys.argv[1], sys.argv[2]
def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}
pac = f"/g/live/{M}/{M}.pac.arcade"   # the stock file when a port build is installed
if not os.path.exists(pac): pac = f"/g/live/{M}/{M}.pac"
tl = arc(arc(open(pac, "rb").read())["timeline.pac"][1])
names = [n for n in tl if re.match(r"scene_\d{4}_\d{3}_default", n)]
# cue kinds: 1 far on, 0 off (both), 3 near on, 2 near off, 4 far off, 5 auto-focus; sorted (frame, on): offs before ons at the same frame
ON, OFF, NEAR, NEAROFF, FAROFF, AUTO = 1, 0, 3, 2, 4, 5
cues, other = [], {}
focus, clip, seq = [], [], []   # record 112 (on, value), 130 / 131 near clip, timeline order of 105-112
flares = []   # records 100 / 101 (frame, timeline order, kind, payload fields)
def setter(pay):
    a, b, st, dur = struct.unpack_from("<4f", pay); return a, b, st, dur, struct.unpack_from("<i", pay, 16)[0] if len(pay) >= 20 else 0
def dur1(pay): return (struct.unpack_from("<f", pay)[0] if len(pay) >= 4 else 0.0,)
def auto(pay):
    n = struct.unpack_from("<i", pay)[0]; v = struct.unpack_from("<6f", pay, 4); cu = struct.unpack_from("<i", pay, 28)[0]
    cid = n if 1 <= n <= 9 else 100 + n - 10 if 11 <= n <= 19 else 0
    if not cid: print(M, "auto-focus member", n, "has no cNN mapping: written as c0 (no member)")
    return (cid,) + v + (cu,)
for n in names:
    t = btl.parse(tl[n][1])
    for tr in t["tracks"]:
        if str(tr["kind"]) != "0" or str(tr["sub"]) != "1": continue
        for fl, ri in tr["pairs"]:
            if fl != 1: continue
            s, d, k, pay, _ = t["recs"][ri]
            if k == 105: cues.append((s, ON, setter(pay)))
            elif k == 109: cues.append((s, OFF, dur1(pay)))
            elif k == 107: cues.append((s, NEAR, setter(pay)))
            elif k == 111: cues.append((s, NEAROFF, dur1(pay)))
            elif k == 110: cues.append((s, FAROFF, dur1(pay)))
            elif k == 106: cues.append((s, AUTO, auto(pay)))
            elif k == 112: focus.append((s, len(seq), pay[0] != 0, struct.unpack_from("<f", pay, 4)[0]))
            elif k == 130: clip.append((s, struct.unpack_from("<f", pay)[0]))
            elif k == 131: clip.append((s, 0.1))   # case 0x83: FUN_140142270(.., 0x3dcccccd)
            elif k == 100: flares.append((s, len(flares), 100, struct.unpack_from("<IIffffffiff", pay)))
            elif k == 101: flares.append((s, len(flares), 101, struct.unpack_from("<If", pay)))
            if k in (105, 106, 107, 109, 110, 111, 112): seq.append((s, k))
cues.sort(key=lambda r: (r[0], r[1] in (ON, NEAR, AUTO)))   # an off and an on at the same frame: off first (stable otherwise)
focus.sort(key=lambda r: (r[0], r[1])); clip.sort(key=lambda r: r[0])
# same-frame record 112 and 105-111: the order the timeline lists them (the player replays the file in line order)
same = [(f, [k for g, k in seq if g == f]) for f in sorted({r[0] for r in focus}) if any(g == f and k != 112 for g, k in seq)]

# Stage default DOF (ll3.exe FUN_14025f570: the stage's light_data.lgt dofData, 6 f32 near full, near start, near k, far start,
# far full, far k, k clamped 0..1, become the filter defaults; FUN_140141c30 enables the filter at song start). The stage is the
# song's fixed arcade stage (live table stage field, /cat/catalog.json "stage"); 0 = picked by the player in the arcade (no
# fixed stage: no stage line, the player then has no stage default DOF), a stage with no stNNN.pac / dofData likewise.
if os.path.exists("/cat/catalog.json"):
    STAGE = next((int(x.get("stage") or 0) for x in json.load(open("/cat/catalog.json", encoding="utf-8"))["songs"] if x.get("music") == int(M)), 0)
else:   # no viewer (12-15): the inventory's stage column, which tools/arcade/inventory.py copied from that same catalog field
    import csv
    STAGE = next((int(r["stage"] or 0) for r in csv.DictReader(open("/o/inventory.csv", encoding="utf-8")) if int(r["music"]) == int(M)), 0)
stage_dof, stage_why = None, "stage %d" % STAGE
def stage_file(sid):
    """the stage id's model file (common.pac.arcade stage_datas.bin s_stage_datas, 56-byte rows: u32 id, u32 file id; one file
    serves several ids, e.g. 311 Saint Snow -> st111; FUN_14025f570 reads the loaded file's light_data.lgt)"""
    for t_, n_, m_ in pac_syms.walk(open("/g/common/common.pac.arcade", "rb").read()):
        if not n_.endswith("stage_datas.bin"): continue
        off, size = pac_syms.syms(m_)["s_stage_datas"]
        for r in range(size // 56):
            i, f = struct.unpack_from("<II", m_, off + 56 * r)
            if i == sid: return f
    return sid
if STAGE:
    sp = "/g/stage/st%03d.pac" % stage_file(STAGE)
    if stage_file(STAGE) != STAGE: stage_why += " (file st%03d)" % stage_file(STAGE)
    if os.path.exists(sp + ".arcade"): sp += ".arcade"
    if os.path.exists(sp):
        for t_, n_, m_ in pac_syms.walk(open(sp, "rb").read()):
            if n_ != "light_data.lgt": continue
            sy = pac_syms.syms(m_)
            if "dofData" in sy and sy["dofData"][1] >= 24:
                v = list(struct.unpack_from("<6f", m_, sy["dofData"][0]))
                v[2] = min(1.0, max(0.0, v[2])); v[5] = min(1.0, max(0.0, v[5])); stage_dof = v
            break
        if stage_dof is None: stage_why += ": no dofData in light_data.lgt"
    else: stage_why += ": no " + os.path.basename(sp)
else: stage_why = "stage picked by the player (no fixed stage)"

def g(x): return repr(round(x, 4))
def flare_colour(stage, fid):
    """FUN_140142c30 case 100: the colour of flare fid on the stage (RRGGBBAA hex)."""
    lc = "/g/live/common/live_common.pac"
    if os.path.exists(lc + ".arcade"): lc += ".arcade"
    for t_, n_, m_ in pac_syms.walk(open(lc, "rb").read()):
        if n_ != "camera_env_datas.bin": continue
        off, size = pac_syms.syms(m_)["s_camera_stage_env_datas"]
        for r in range(size // 0x50):   # row count = symbol size / 0x50 (FUN_140261f30)
            sid, cnt, ptr = struct.unpack_from("<IIQ", m_, off + 0x50 * r)
            if sid != stage: continue
            for j in range(cnt):
                if struct.unpack_from("<I", m_, ptr + 8 * j)[0] == fid: return m_[ptr + 8 * j + 4:ptr + 8 * j + 8].hex()
            return m_[ptr + 4:ptr + 8].hex()   # id not listed: element 0 (count 0 reads it too)
        return "ffffffff"                      # stage not listed: 0xffffffff
    raise RuntimeError("no camera_env_datas.bin in " + lc)
BLEND = {0: 0, 1: 4, 2: 2, 3: 3}   # DAT_140593790 (blend index -> draw blend mode, FUN_14011b4d0)
flare_lines, flare_tex, flare_why = [], {}, ""
if flares and not STAGE:
    flare_why = "%d flare records left out: the colour is the stage's and the player picks the stage" % len(flares)
elif flares:
    for f, i, k, p in sorted(flares, key=lambda r: (r[0], r[1])):
        if k == 101: flare_lines.append((f, 4, i, "%d flareoff %d %s" % (f, p[0], g(p[1])))); continue
        fid, tex, st, x, y, deg, hw, hh, bl, sc, fade = p
        if bl not in BLEND: print(M, "flare", fid, "blend index", bl, "reads past DAT_140593790: left out"); continue
        flare_tex.setdefault(tex, None)
        flare_lines.append((f, 4, i, "%d flare %d %d %s %s %s %s %s %s %s %d %s %s" % (f, fid, tex, flare_colour(STAGE, fid), g(st), g(x), g(y),
                            g(deg), g(hw), g(hh), BLEND[bl], g(sc), g(fade))))
    if flare_tex:   # texture index = n-th tex entry of common.pac -> filter_tex.pac (FUN_14026bb50 / 14026b990)
        cp = "/g/common/common.pac"
        if os.path.exists(cp + ".arcade"): cp += ".arcade"
        ft = next((m_ for t_, n_, m_ in pac_syms.walk(open(cp, "rb").read()) if n_ == "filter_tex.pac"), None)
        texs = [(n_, b_) for t_, n_, b_ in pac_syms.walk(ft) if t_ == "tex"] if ft else []
        from tex2png import decode
        for n in sorted(flare_tex):
            if 0 <= n < len(texs):
                fn = os.path.splitext(texs[n][0])[0] + ".png"; decode(texs[n][1]).save(os.path.join(OUT, fn)); flare_tex[n] = fn
            else: print(M, "flare texture", n, "not in filter_tex.pac (%d textures): drawn untextured" % len(texs))
        # a texture that is not there is written as -1 (untextured), the index the player and gate_check read that way
        flare_lines = [(f, c, i, " ".join(t[:3] + ["-1"] + t[4:]) if t[1] == "flare" and flare_tex.get(int(t[3])) is None else l)
                       for f, c, i, l in flare_lines for t in [l.split(" ")]]
    flare_why = "stage %d" % STAGE

dst = f"{OUT}/dofcue_{M}.txt"
if not any(c in (ON, NEAR, AUTO) for _, c, _ in cues) and not focus and not clip and stage_dof is None and not flare_lines:
    if os.path.exists(dst): os.remove(dst)
    print(M, "no DOF records and no stage DOF (scene files: %s; %s)" % (",".join(names) or "none", stage_why)); sys.exit(0)
cam = f"{OUT}/{M}.arcc"; starts = set()
if os.path.exists(cam):
    b = open(cam, "rb").read(); frames = struct.unpack_from("<i", b, 8)[0]; o = 16 + frames * 32
    if len(b) >= o + 4:
        n = struct.unpack_from("<i", b, o)[0]; starts = {e + 1 for e in struct.unpack_from("<%di" % n, b, o + 4)}
VERB = {OFF: "off", NEAROFF: "nearoff", FAROFF: "faroff"}
with open(dst, "w") as o:
    o.write("# arcade far-DOF cues for %s.arcc (camera frames): '<frame> on <far start m> <far full m> <strength> <duration frames> <curve>'"
            " or '<frame> off <duration frames>'\n" % M)
    o.write("# from %s records 105 / 109, tools/arcade/batch/arc_dof.py\n" % ",".join(names))
    o.write("# near DOF (records 107 / 111 / 110; 109 'off' ends far and near): '<frame> near <near full m> <near start m> <strength>"
            " <duration frames> <curve>', '<frame> nearoff <duration frames>', '<frame> faroff <duration frames>'\n")
    o.write("# auto-focus (record 106, distances follow a member every frame): '<frame> auto c<id> <far a off m> <far b off m> <far strength>"
            " <near off m> <near strength> <duration frames> <curve>'\n")
    o.write("# stage default DOF (the song's fixed arcade stage, light_data dofData): 'stage <near full m> <near start m> <near k> <far start m>"
            " <far full m> <far k>' (%s)\n" % stage_why)
    o.write("# interest DOF (record 112): '<frame> focus <0|1> <value>'; near clip (records 130 / 131): '<frame> nearclip <m>' (131 = 0.1, the default)\n")
    o.write("# flare bands (records 100 / 101): '<frame> flare <id> <tex> <RRGGBBAA> <strength> <x> <y> <deg> <half w> <half h> <blend mode>"
            " <scale> <fade in frames>', '<frame> flareoff <id> <duration frames>', 'flaretex <tex> <png>' (%s)\n" % (flare_why or "no flare records"))
    if stage_dof is not None: o.write("stage %s\n" % " ".join(g(x) for x in stage_dof))
    for n, fn in sorted(flare_tex.items()):
        if fn: o.write("flaretex %d %s\n" % (n, fn))
    # one list in replay order: per frame the cues as sorted above, a 112 before or after them as the timeline lists it
    lines = []
    for i, (f, c, p) in enumerate(cues):
        if c == AUTO: l = "%d auto c%d %s %s %s %s %s %s %d" % ((f, p[0]) + tuple(g(x) for x in p[1:7]) + (p[7],))
        elif c in (ON, NEAR): l = "%d %s %s %s %s %s %d" % (f, "on" if c == ON else "near", g(p[0]), g(p[1]), g(p[2]), g(p[3]), p[4])
        else: l = "%d %s %s" % (f, VERB[c], g(p[0]))
        lines.append((f, 1, i, l))
    for f, si, on, v in focus:
        first = next((j for j, (h, k) in enumerate(seq) if h == f and k != 112), None)
        lines.append((f, 0 if first is None or si < first else 2, si, "%d focus %d %s" % (f, int(on), g(v))))
    for i, (f, v) in enumerate(clip): lines.append((f, 3, i, "%d nearclip %s" % (f, g(v))))
    lines += flare_lines
    for *_, l in sorted(lines): o.write(l + "\n")
ons = [p for _, c, p in cues if c == ON]; nears = [p for _, c, p in cues if c == NEAR]
print(M, "%d on / %d off cues, %d on cut marks%s; on with duration %d, off with duration %d, curves %s, full<=start %d, start<=0 %d; "
      "near %d (with duration %d, curves %s, start<=full %d, strength 0 %d), nearoff %d, faroff %d; not played %s" % (
    len(ons), sum(1 for _, c, _ in cues if c == OFF), sum(1 for f, _, _ in cues if f in starts), "" if starts else " (no cut marks)",
    sum(1 for p in ons if p[3] > 0), sum(1 for _, c, p in cues if c in (OFF, NEAROFF, FAROFF) and p[0] > 0), sorted({p[4] for p in ons}),
    sum(1 for p in ons if p[1] <= p[0]), sum(1 for p in ons if p[0] <= 0),
    len(nears), sum(1 for p in nears if p[3] > 0), sorted({p[4] for p in nears}), sum(1 for p in nears if p[1] <= p[0]),
    sum(1 for p in nears if p[2] == 0), sum(1 for _, c, _ in cues if c == NEAROFF), sum(1 for _, c, _ in cues if c == FAROFF), other or "-"))
autos = [p for _, c, p in cues if c == AUTO]
if autos:
    have = {int(m.group(1)) for x in os.listdir(OUT) for m in [re.fullmatch(r"c(\d+)\.arcd", x)] if m}
    print(M, "auto-focus %d (members %s, not in this folder %s)" % (len(autos), sorted({p[0] for p in autos}), sorted({p[0] for p in autos} - have) or "-"))
if focus or clip or stage_dof is not None or same:
    print(M, "stage DOF %s (%s); 112 focus %d (on %d, values %s), same frame as 105-111 (timeline order): %s; near clip %s" % (
        stage_dof, stage_why, len(focus), sum(1 for r in focus if r[2]), sorted({round(r[3], 2) for r in focus}), same or "-",
        [(f, round(v, 4)) for f, v in clip] or "-"))
if flares: print(M, "flares: %d lines (%s), textures %s" % (len(flare_lines), flare_why, flare_tex or "-"))
