"""BATCH version of notes/arcade_test/faces/export_face.py: arcade lip sync + expressions of any song -> face_<music>.txt for
the player (SIFAS head mode), keyed by SIFAS character (c<id>) so any lineup chosen in the UI gets the right face.
Args: <music 4-digit> <out dir> <arcade lineup ids, comma, slot order> [sifas lip dump file] [expr rule pos:<p=char,...>|char] [SIFAS live]
Lip clock (SIFAS t = chart frame / 60 + LAG) comes from the chart header (see "lip clock FROM THE DATA"; needs arg 6). With a
SIFAS lip dump (player -dumplip) it is checked against SIFAS mouths (same-vowel onset votes, method of
notes/arcade_test/faces/lagscan.py), and the track numbering is checked by who sings when (track_match).
Writes <out>/face_check.json.
Lip and expression tracks are numbered by character (rule "char", checked on 0020 against arcade stills; the older
"pos:" rule that read them as SIFAS positions was wrong). Subs that point at a character outside the lineup are listed
in face_check.json (lip_subs_outside_lineup / expr_subs_outside_lineup) so songs where the rule breaks show up."""
import sys, os, struct, json, glob
sys.path.insert(0, "/tools"); sys.path.insert(0, "/bp"); sys.path.insert(0, "/deps")
import numpy as np
from pac_list import parse_arc, unpack_cmp
import btl
from bmar_dump import chunks
import arc_facesim as AS

SONG, OUT = sys.argv[1], sys.argv[2]
LINEUP = [int(x) for x in sys.argv[3].split(",")]                    # arcade char ids, arcade slot 1..9
DUMP = sys.argv[4] if len(sys.argv) > 4 and sys.argv[4] != "-" else None
RULE = sys.argv[5] if len(sys.argv) > 5 else "char"
FPS = 60.0
sid = lambda a: a + 90 if a > 10 else a                               # arcade char id -> SIFAS member id (c11 = 101 Chika)


def arc(b):
    if b[:4] == b"cmp\0": b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}


pac = f"/g/live/{SONG}/{SONG}.pac.arcade"
if not os.path.exists(pac): pac = f"/g/live/{SONG}/{SONG}.pac"
tl = arc(arc(open(pac, "rb").read())["timeline.pac"][1])
lipname = next((n for n in tl if n.startswith("score_%s_lyrics" % SONG)), None)
chrname = "scene_chara_%s_00.btlb" % SONG
LIP = btl.parse(tl[lipname][1]) if lipname else None
CHR = btl.parse(tl[chrname][1]) if chrname in tl else None
check = dict(song=SONG, lip_file=lipname, chara_file=chrname if CHR else None, expr_rule=RULE, expr_verified=SONG == "0020" and RULE == "char")

pb = open("/faces/facial_preset_datas.bin", "rb").read()
def sym(b, want):
    p = 0x0C
    while b[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, h, dsz = struct.unpack_from("<IIQQII", b, p + 4); p += 36
        if b[noff:b.index(b"\0", noff)].decode() == want: return b[doff:doff + dsz]
pd = sym(pb, "s_facial_preset_datas"); PRESET = {}
for r in range(0, len(pd), 72):
    pid, n = struct.unpack_from("<2I", pd, r)
    PRESET[pid] = [struct.unpack_from("<If", pd, r + 8 + 8 * j) for j in range(n)]

# ismall -> SIFAS I x 0.8: the arcade ismall morph opens the lips 0.51..1.22 times as far as i (centre-line lip gap of the
# exported arcade faces: You 0.51, Hanamaru 0.73, Eli 0.77, Chika 0.83, Leah 0.90, Sarah 1.22; median 0.80). Was 0.6 (guess).
VOWEL = {1: (1, 1.0), 2: (2, 1.0), 3: (2, 0.8), 4: (3, 1.0), 5: (4, 1.0), 6: (5, 1.0), 7: (6, 1.0)}
# Mouth parts of the expression presets (scene_chara type 10, the same clip numbers as the eye parts): the arcade opens the
# mouth with them where the lyric track has nothing (1110 HAPPY PARTY TRAIN 15.9-17.5 s: Chika shouts on preset 48 = a, no
# lip records until 40 s). 1573 such records in 107 of 125 songs were dropped before (only eye parts were read).
# clip 1..7 = the vowels as above, 10 smile / 11 happy = SIFAS Mouth 7 Smile / 8 Laugh (faces.md table), 302 ikime (lip gap
# 1.32-1.41 x i: I at full weight), 303 osmall (0.47-0.61 x o: O x 0.5), 300 abig / 301 asmall (A, 0.72-0.79 x a: A x 0.75).
# Clip 0 (default, 87 records) is the rest mouth = no clip here.
MOUTH_PART = dict(VOWEL); MOUTH_PART.update({10: (7, 1.0), 11: (8, 1.0), 300: (1, 1.0), 301: (1, 0.75), 302: (2, 1.0), 303: (5, 0.5)})
def preset_mouth(pid):
    out = {}
    for c, w in PRESET.get(pid, []):
        if c in MOUTH_PART and w > 0:
            idx, k = MOUTH_PART[c]; out[idx] = min(1.0, out.get(idx, 0) + k * w)
    return sorted(out.items())
CLOSE_LV = {110: .1, 111: .2, 112: .4, 113: .6, 114: .8, 115: 1.0}
SMILE_LV = {120: .1, 121: .2, 122: .4, 123: .6, 124: .8, 125: 1.0}
WINK = {102: 12, 103: 13, 104: 12, 105: 13}
def preset_eye(pid):
    cl = PRESET.get(pid, [])
    for c, w in cl:
        if c in WINK: return WINK[c], 1.0
    for c, w in cl:
        if c in SMILE_LV and SMILE_LV[c] * w >= 0.3: return 5, min(1.0, SMILE_LV[c] * w)
        if c in CLOSE_LV:
            v = CLOSE_LV[c] * w
            if v >= 0.9: return 1, 1.0
            if v >= 0.3: return 2, 1.0
        # clip 100 (blink, 10 frames: shut at frame 4, open at 10) is no eye line: it plays once, a K line below (12-09)
    for c, w in cl:
        if c == 101: return 4, 1.0
    # Brow-only moods (browsad 230-232, browanger 240-242) are no eye line: SIFAS Eye 15 Sad / 16 Angry reshape the whole eye
    # region, so members glared (10010 18-19 s, 91370 from 106.6 s). They are B lines instead (BROW below): the arcade clip
    # values on FaceRig's brow-only shapes (the brows of SIFAS eye_facial_015 / 016 alone; user 12-08, C1). Lid levels under
    # 0.3 (blink10 / 20, smileblink10 / 20: presets 74 / 75 / 98 / 99) are H lines (LID below), not an eye line.
    return None
# B lines (user 12-08, C1): the arcade brow clips sad 230-232 / anger 240-242 (up / middle / down: the presets use 231, 232 and
# 241) -> FaceRig brow-only shape 1 sad / 2 anger, weight = the clip's value in the arcade facial module (arc_facesim: weight
# fade x preset weight x the clip's morph keys), per 60 fps frame. SIFAS has one sad and one angry brow, so the three heights
# of a mood share it.
BROW = {1000 + c: 1 for c in (230, 231, 232)}; BROW.update({1000 + c: 2 for c in (240, 241, 242)})
# Brow depth (12-08, c1m): one B line set per clip, its weight times BROW_K[arcade id][clip], the measured scale that maps the
# SIFAS brow shape (015 sad / 016 angry, brow islands) onto the arcade clip's morph (notes/overnight/c1m/brow_ratio.py: per
# side, 8 bins along the brow, mean delta / brow-centroid spacing of each head; least squares k, R2 = fit quality; the face
# mesh is the same in every outfit, checked d001 / d101 against d002 / d090). Only pairs whose scaled SIFAS profile fits the
# arcade one with R2 >= 0.9 get a k; the others differ in kind (the arcade middle clips tilt the brow, SIFAS 015 / 016 also
# lower it as a whole), no scale matches them, so they stay 1.0 (notes/overnight/agents_1208/c1m.md). The B line's 8th field is
# the clip and the 9th the k applied (FaceRig -arcbrowscale 0, TEST: divides it out = the weights before 12-08 c1m). Only when
# the face key is the character's own SIFAS id (a stand-in's face is another member's: 1.0).
BROW_K = {3: {232: 0.7248}, 4: {232: 0.8447}, 5: {231: 0.8799, 232: 1.2542}, 6: {231: 0.8515}, 7: {231: 0.6490, 232: 1.0146},
          8: {231: 0.7213, 232: 1.0470}, 9: {232: 0.5319}, 12: {232: 1.0473}, 13: {232: 1.2787}, 18: {232: 0.9602, 241: 0.6124},
          19: {232: 0.6088}}   # arcade id -> {clip: k}; R2 0.900-0.956 (c1m.md table)
# H lines (user 12-08, C1): lid levels under 0.3 that preset_eye leaves out, on the SIFAS lid shapes at the traced level: blinkN
# -> Eye 1 Close x N/100, smileblinkN -> Eye 5 Close_Smile x N/100, times the clip's value as above. Exactly the clips whose
# level x preset weight is under 0.3 in every preset that has them (checked below against preset_eye), so a lid is either an
# E line or an H line, never both.
LID = {1000 + c: (1, v) for c, v in CLOSE_LV.items() if v < 0.3}; LID.update({1000 + c: (5, v) for c, v in SMILE_LV.items() if v < 0.3})
for _pid, _cl in PRESET.items():
    _lids = [(c, w) for c, w in _cl if c in CLOSE_LV or c in SMILE_LV]
    if not _lids: continue
    _h = [1000 + c in LID for c, w in _lids]
    if any(_h):
        assert all(_h) and preset_eye(_pid) is None, ("preset lid split between E and H lines", _pid, _cl)
        assert all((CLOSE_LV.get(c) or SMILE_LV.get(c)) * w < 0.3 for c, w in _lids), ("H lid at 0.3 or more", _pid, _cl)
    else:
        assert preset_eye(_pid) is not None, ("lid preset with neither an E nor an H line", _pid, _cl)

# ---- lip tracks: sub 1 = everyone, sub (slot + 1) = that slot's member
lipsubs = {}
if LIP:
    for tr in LIP["tracks"]:
        if tr["kind"] != 15: continue
        lipsubs[tr["sub"]] = [(LIP["recs"][ri][0], LIP["recs"][ri][1], struct.unpack_from("<i", LIP["recs"][ri][3])[0]) for fl, ri in tr["pairs"] if fl]
# Tracks are numbered by CHARACTER, not by stage slot (checked on 0020 against 52 arcade stills: Eli/Hanayo eyes close
# and open with subs 2/8, Umi/Nozomi with 4/7, the three singers per phrase are lip subs 2/5/8 = Honoka/Umi/Nozomi):
# lip sub n = character no. n - 1, scene_chara sub p = character no. p; character no. = arcade id (muse), id - 10 (Aqours)
# or id - 11 (Saint Snow c21 Sarah = 10, c22 Leah = 11: 1380 and 1900 use lip subs 11/12 and expression subs 10/11).
cno = lambda a: a - 11 if a > 20 else (a - 10 if a > 10 else a)
arc_of = {cno(a): a for a in LINEUP}   # character no. -> arcade id
own = {cno(a) for a in LINEUP}
used_lip = {s - 1 for s in lipsubs if s > 1 and lipsubs[s]}   # 1190 has empty subs 11/12 (characters 10/11): ignored
check["lip_subs_outside_lineup"] = sorted(used_lip - own)
arc_clips = {}   # SIFAS member id -> merged [t0 chart s, t1, idx, w]
for a in LINEUP:
    cl = []
    for s, d, v in sorted(lipsubs.get(1, []) + lipsubs.get(cno(a) + 1, [])):
        if v not in VOWEL: continue
        idx, w = VOWEL[v]; t0, t1 = s / FPS, (s + d) / FPS
        if cl and cl[-1][2] == idx and t0 <= cl[-1][1] + 1e-3:
            cl[-1][1] = max(cl[-1][1], t1); cl[-1][3] = max(cl[-1][3], w); continue
        cl.append([t0, t1, idx, w])
    arc_clips[sid(a)] = cl
check["lip_clips"] = {str(k): len(v) for k, v in arc_clips.items()}

NAME2IDX = {"a": 1, "i": 2, "u": 3, "e": 4, "o": 5, "n": 6}   # SIFAS paramName -> the mapped arcade idx above
# ---- lip clock FROM THE DATA: the lip track is the lyric .scd chart in ticks at the chart tempo, tick 0 = frame 0 (0020:
# tick 17280 at 346820 us/beat = frame 749.2, the first lip record). The rhythm-game note charts (same tick grid) carry
# the music time of tick 0 in ms at header +0x14 (0020: 5549, 1180: 7594; the arcade audio puts the notes on the music
# onsets at 5.55 s / 7.58 s, lip_clock.py). Arcade music = SIFAS music + a (offsets.csv), so LAG = ms/1000 - a - LEAD.
# LEAD 0.18 s is the exe's constant, not a fit: the arcade evaluates the lyric (lip) timeline 0xb4 ms = 180 ms ahead of
# the scene timeline and lets scene_chara records go 0xb4 ms before their end (ll3.exe 12b930 / 12b280 / 12bc30, offset
# +0x84 = 0xb4). An earlier comment called it a vote fit over 58 songs; that fit landed on the same value.
LIVE = sys.argv[6] if len(sys.argv) > 6 else None
LEAD = 0.18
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
note_ms = sorted({struct.unpack_from("<i", p, 0x14)[0] for n, p in walk(open(pac, "rb").read())
                  if n.startswith("score_%s_0" % SONG) and n.endswith("_ch1.scd")})
check["chart_tick0_ms"] = note_ms
DATA_LAG = None
# The difficulties may disagree by a few ms (0200: 6713 for 00..02, 6706 for 03..04; the notes of all of them land on the
# audio onsets at 6.71 s, stream_by_notes.py). Within one frame (1/60 s) that is below what the lip clock can resolve
# (LEAD itself spreads -0.08..-0.26 s), so the median is used; a larger spread leaves the clock unmeasured.
if LIVE and note_ms and note_ms[-1] - note_ms[0] <= 1000 / FPS:
    aoff = {r["sifas_live"]: r for r in __import__("csv").DictReader(open("/o/audio/offsets.csv"))}.get(LIVE)
    if aoff: DATA_LAG = float(__import__("statistics").median(note_ms)) / 1000 - float(aoff["offset_s"]) - LEAD
# ---- check of that clock against SIFAS's own mouths: same-vowel onset differences, votes within 50 ms
LAG = None
if DUMP and os.path.exists(DUMP):
    sif, sifd = {}, {}
    for line in open(DUMP):
        f = line.split()
        if len(f) < 6: continue
        cid = int("".join(ch for ch in f[0] if ch.isdigit())); sif.setdefault(cid, []).append((float(f[2]), NAME2IDX.get(f[5].lower(), -1)))
        sifd.setdefault(cid, []).append((float(f[2]), float(f[2]) + float(f[3])))
    diffs = []
    for cid, on in sif.items():
        ao = [(c[0], c[2]) for c in arc_clips.get(cid, [])]
        for st, k in on:
            diffs += [st - a for a, ka in ao if ka == k and -60 < st - a < 60]
    if diffs:
        h, e = np.histogram(diffs, bins=np.arange(-60, 60.001, 1 / 60))
        i = int(h.argmax()); LAG = float(e[i] + 1 / 120)
        second = int(np.sort(h)[-2])

        def hit_rate(lag):
            hits = tot = 0
            for cid, on in sif.items():
                ao = [(c[0] + lag, c[2]) for c in arc_clips.get(cid, [])]
                for st, k in on:
                    tot += 1; hits += any(abs(a - st) < 0.1 and ka == k for a, ka in ao)
            return hits / max(1, tot), tot
        rate, tot = hit_rate(LAG)
        # Without the chart header (older path): the lip clock was voted per song; a single-bin peak is noisy, so the
        # measured lag and 1.917 are compared by their votes within 50 ms and the one with more wins.
        FIXED = 1.917
        rate_fixed, _ = hit_rate(FIXED)
        dv = np.array(diffs)
        win = lambda x: int((np.abs(dv - x) < 0.05).sum())
        src = "measured"
        if DATA_LAG is not None:
            LAG, src = DATA_LAG, "chart header"; rate, _ = hit_rate(LAG)
        elif abs(LAG - FIXED) > 0.05 and win(FIXED) > win(LAG):
            LAG, rate, src = FIXED, rate_fixed, "1.917 (more votes within 50 ms than the measured peak)"
        check.update(lip_lag=round(LAG, 3), lag_source=src, measured_lag=round(float(e[i] + 1 / 120), 3), lag_votes=int(h[i]),
                     next_best_votes=second, sifas_onsets=tot, same_vowel_hits=round(rate, 3),
                     hits_at_measured=round(hit_rate(float(e[i] + 1 / 120))[0], 3), hits_at_fixed=round(rate_fixed, 3),
                     votes_50ms_measured=win(e[i] + 1 / 120), votes_50ms_fixed=win(FIXED), votes_50ms_chosen=win(LAG),
                     votes_50ms_median_elsewhere=int(np.median([win(x) for x in np.arange(-10, 10, 0.25)])),
                     sifas_members=sorted(sif))
        # vote peak near the chosen clock: the SIFAS mouths lead the chart beat by 0.08..0.26 s depending on the song, so the
        # check is that the peak of the 50 ms votes within +-0.4 s of LAG lies close to LAG and clearly above the background
        span = np.round(np.arange(-0.4, 0.401, 0.01), 2); vs = [win(LAG + d) for d in span]; k = int(np.argmax(vs))
        check.update(vote_peak_offset=float(span[k]), vote_peak_votes=int(vs[k]))
        # ---- track numbering from the data: who sings when. Activity at 10/s over the song: arcade character x = its OWN
        # lip sub (sub 1 = everyone is left out), SIFAS member y = its mouth clips. Unison parts are shared by everyone and
        # cancel in the correlation, solo / part lines decide. Characters whose own tracks are identical are one group:
        # matching any member of the group counts.
        T = max([e1 for v in sifd.values() for _, e1 in v] + [1.0]) + 1
        def act(iv):
            x = np.zeros(int(T * 10) + 1)
            for t0, t1 in iv:
                i0, i1 = max(0, int(t0 * 10)), min(len(x), int(t1 * 10) + 1)
                if i1 > i0: x[i0:i1] = 1
            return x
        sv = {cid: act(v) for cid, v in sifd.items()}
        owntr = {a: tuple((s, d) for s, d, v in lipsubs.get(cno(a) + 1, []) if v in VOWEL) for a in LINEUP}
        tm = {}
        for a in LINEUP:
            if len(owntr[a]) < 5: continue
            ax = act([(s / FPS + LAG, (s + d) / FPS + LAG) for s, d in owntr[a]])
            sc = {cid: float(np.corrcoef(ax, y)[0, 1]) if ax.std() > 0 and y.std() > 0 else 0.0 for cid, y in sv.items()}
            grp = sorted(sid(b2) for b2 in LINEUP if owntr[b2] == owntr[a])
            bst = max(sc, key=sc.get)
            tm[str(sid(a))] = dict(best=bst, own=round(sc.get(sid(a), 0), 3), best_score=round(sc[bst], 3), same_track=grp,
                                   ok=bst in grp)
        check["track_match"] = tm
        check["track_match_ok"] = sum(v["ok"] for v in tm.values())
        check["track_match_n"] = len(tm)
if LAG is None and DATA_LAG is not None:
    LAG, check["lip_lag"], check["lag_source"] = DATA_LAG, round(DATA_LAG, 3), "chart header (no SIFAS lips to check)"
if LAG is None:
    LAG = float(os.environ.get("ARC_LAG", "nan")); check["lip_lag"] = "not measured"
if not np.isfinite(LAG):
    # no lip clock (no offsets.csv row, chart tick0 values apart, no ARC_LAG): every time would be "nan". No new face file
    # then, only face_check.json for check_song.py's "lip clock measured" gate, and a non-zero exit. A face file from an
    # earlier run stays as it was (it was made with a lip clock; deleting it took the faces off a song that had them, audit 12-05)
    json.dump(check, open(f"{OUT}/face_check.json", "w"), indent=1)
    kept = os.path.exists(f"{OUT}/face_{SONG}.txt")
    sys.exit(f"{SONG}: no lip clock (lip_lag {check.get('lip_lag')}): face_{SONG}.txt not written"
             + (" (the earlier one is kept)" if kept else "") + " (ARC_LAG=<s> sets one by hand)")

out = []
# ---- the arcade facial module per character (arc_facesim.py, ported from ll3.exe): lip sync envelope, expression mouths,
# blinks. Lip records play on the lip clock (LAG), scene_chara records on the expression clock (XLAG = LAG + LEAD; the exe
# runs the lyric timeline 0xb4 ms = LEAD ahead of the scene timeline, 12b930) and a scene_chara record lets go 0.18 s before
# its end (12b280 / 12bc30 test end <= now + 0xb4 ms). Run on one 60 fps grid of the SIFAS clock.
# SIFAS mouth index per arcade clip: 1-7 the lyric vowels (VOWEL: ismall = I x 0.8), 10 smile / 11 happy = Mouth 7 / 8, 300-303
# as MOUTH_PART; clip 0 (the rest mouth) has no SIFAS clip (= the rest pose FaceRig blends back to).
SIM_MOUTH = {1000 + c: v for c, v in MOUTH_PART.items()}
ANIMS = AS.anim_table(open("/faces/facial_datas.bin", "rb").read())
SIF_IDS = [int(x) for x in sys.argv[7].split(",")] if len(sys.argv) > 7 and sys.argv[7] not in ("", "-") else None
key_of = {a: (SIF_IDS[i] if SIF_IDS else sid(a)) for i, a in enumerate(LINEUP)}   # face file key c<id> per arcade id


def chr_pac(a):
    return arc(open("/g/chr/c%02d/c%02d.pac" % (a, a), "rb").read())


def eye_control(top):   # data.pac/facial_data.bin s_eye_control_data: 2 node names, f0 pitch max, f1 pitch min, f2 yaw, f3 gain
    d = arc(top["data.pac"][1])["facial_data.bin"][1]
    b = sym(d, "s_eye_control_data")
    return struct.unpack_from("<4f", b, 16)


if LAG == LAG:   # not NaN
    XLAG = LAG + LEAD; check["expr_lag"] = round(XLAG, 3)
    rng = AS.XorShift128()
    sims, curves, ev = {}, {}, {}
    for a in LINEUP:
        top = chr_pac(a)
        cv = AS.facial_curves(top["motion.pac"][1], arc, chunks, parse_arc)
        curves[a] = {1000 + c: k for c, (k, ln) in cv.items()}
        sims[a] = AS.Facial(ANIMS, {1000 + c for c in cv}, {1000 + c: ln for c, (k, ln) in cv.items()}, rng)
        f0, f1, f2, f3 = eye_control(top)
        out.append(("C", "c%d" % key_of[a], f0, f1, f2, f3, 0, 0))
        ev[a] = []
        # lip sync: sub 1 (everyone) and the own sub, record start = setLipSync(1000 + vowel), end = setLipSync(-1) (13df20 /
        # 12c9b0); at one time sub by sub, inside a sub an end before a start (AS.order_events: hooked 12-08)
        for sb in (1, cno(a) + 1):
            for s, d, v in lipsubs.get(sb, []):
                ev[a].append((s / FPS + LAG, 1, "lip", (1000 + v, sb)))
                ev[a].append(((s + d) / FPS + LAG, 0, "lip", (-1, sb)))
    win = {a: [] for a in LINEUP}; tear = {a: [] for a in LINEUP}
    if CHR:
        for tr in CHR["tracks"]:
            p = tr["sub"]
            if not (1 <= p <= 9 or p in own): continue   # 10/11 = Saint Snow, only when they are in the lineup
            if p not in own:
                check.setdefault("expr_subs_outside_lineup", []).append(p); continue
            a = arc_of[p]; cid = "c%d" % key_of[a]
            for fl, ri in tr["pairs"]:
                if not fl: continue
                s, d, k, pay, _ = CHR["recs"][ri]
                t0 = s / FPS + XLAG; t1 = max(t0, (s + d) / FPS + XLAG - LEAD)   # lets go 0.18 s early
                if k == 10:   # facial preset: u32 id, u8 flag ('e' = full weight at once), u8 blend-in, u8 blend-out frames, f32 speed
                    pid = struct.unpack_from("<I", pay)[0]; flag, bin_, bout = pay[4], pay[5], pay[6]
                    spd = struct.unpack_from("<f", pay, 8)[0] if len(pay) >= 12 else 1.0
                    if d <= 0: check["expr_zero_len"] = check.get("expr_zero_len", 0) + 1
                    ev[a].append((t0, 1, "pre", (PRESET.get(pid, []), flag == 101, bin_, spd)))
                    ev[a].append((t1, 0, "pend", (PRESET.get(pid, []), bout)))
                    e = preset_eye(pid)
                    if e is None and any(c == 100 for c, w in PRESET.get(pid, [])):   # a blink preset (K lines, 12-09): face_all.py's clock check
                        check.setdefault("preset_blinks", []).append([cid, round(t0, 3)])
                    if e is not None:
                        # eye: on from the start, fading out over the blend-out after it lets go; the visible fade-in is the
                        # clip's own 6-frame ramp at the preset speed (motion.pac keys, all characters) under the blend-in fade:
                        # one ease of the longer of the two (SIFAS eye shapes have no separate clip time here)
                        ein = max(bin_, (6.0 / spd) if spd > 0 else 0.0) / FPS
                        # end on the facial module's 60 fps grid: it lets go on the first frame at or after t1 and that frame
                        # already shows 1/bout of the blend-out (curve 5, FaceRig: (1 - u)^2), so the line ends bout - 1 frames
                        # after that frame (12-08 fx5: one frame late against the arcade capture before)
                        kl = np.ceil(t1 * FPS - 1e-6)
                        out.append(("E", cid, t0, max(t0, (kl - 1 + bout) / FPS), e[0], e[1], ein, bout / FPS))
                elif k == 20:   # enableSuppressBlink: blinking off (and the blink anims gone) until it lets go
                    win[a].append((t0, t1, "W"))
                elif k == 21:   # eye look-at: b0 mode (0 camera, 1 a character, 2 fixed point), b1 rate flag, b2 point, b3 part, u32 char no.
                    mode, flag, point, part = pay[0], pay[1], pay[2], pay[3]; tch = struct.unpack_from("<I", pay, 4)[0]
                    rate = 1.0 if flag == 101 else (0.08 if flag == 99 else 0.34)
                    if mode == 1:   # a character not in the lineup (or 0) -> the record's own character (12c3a0 c5cf0 fallback)
                        ta = arc_of.get(tch, a); win[a].append(("G", cid, t0, t1, 1, key_of[ta], part if part < 3 else 0, rate))
                    elif mode == 2: win[a].append(("G", cid, t0, t1, 2, 0, point if point < 8 else 0, rate))
                    else: win[a].append(("G", cid, t0, t1, 0, 0, 0, rate))
                elif k == 22:   # lookSensitive: u32 percent, b4 rate flag
                    flag = pay[4]; rate = 1.0 if flag == 101 else (0.08 if flag == 99 else 0.34)
                    win[a].append(("S", cid, t0, t1, struct.unpack_from("<I", pay)[0] / 100.0, rate, 0, 0))
                elif k == 17:   # enableTearyEyes(chars, f32 speed = payload +0): 12c3a0 case 0x11 -> vtable +0x40 -> 13ddf0
                    tear[a].append((t0, 1, struct.unpack_from("<f", pay)[0]))
                    tear[a].append((t1, 0, 0.0))   # its end: disableTearyEyes (12c9b0 case 0x11 -> 13dec0), per record
    # Types 20 / 21 / 22 keep ONE pending end per character and type (12c3a0 stores start + length at +0xac / +0xa8 / +0xb0
    # of the character's slot, 12bc30 fires it once): a record that starts while another one of its type is on replaces the
    # pending end, so the earlier window ends where the later one starts and only the later end fires.
    check["no_blink_windows"] = {str(key_of[a]): [[round(w[0], 2), round(w[1], 2)] for w in sorted(x for x in win[a] if x[2] == "W")]
                                 for a in LINEUP}
    for a in LINEUP:
        for kind in "WGS":
            ws = sorted((w for w in win[a] if (w[2] if kind == "W" else w[0]) == kind), key=lambda w: w[0] if kind == "W" else w[2])
            for i, w in enumerate(ws):
                if kind == "W":
                    t1 = min(w[1], ws[i + 1][0]) if i + 1 < len(ws) and ws[i + 1][0] < w[1] else w[1]
                    ev[a].append((w[0], 1, "sup", True))
                    if t1 == w[1]: ev[a].append((t1, 0, "sup", False))   # replaced: blinking stays off into the next one
                else:
                    t1 = min(w[3], ws[i + 1][2]) if i + 1 < len(ws) and ws[i + 1][2] < w[3] else w[3]
                    out.append(w[:3] + (t1,) + w[4:])
    # T lines: teary eyes, the eye-highlight noise clip 400 (anim 1400) on the arcade head's 6 Bip001_eyeHi_* nodes (ArcHd,
    # eyehi_export.py). 13ddf0 plays it only when the character's flag +0x1e56 is off (sets it), at clip time 0, full weight at
    # once, clip speed = the record's float; anim flag 0x20 makes its player loop (bbf9b: cf440's loop byte = flags >> 5 & 1;
    # c9b90 copies it to the player, c9b20 wraps the time). Any record end turns it off (13dec0: flag off, group 4 removed at
    # once), so overlapping records give one window from the first start to the first end after it.
    for a in LINEUP:
        on = None
        for t, kind, spd in sorted(tear[a], key=lambda e: (e[0], e[1])):
            if kind == 1 and on is None: on = (t, spd)
            elif kind == 0 and on is not None:
                out.append(("T", "c%d" % key_of[a], on[0], t, on[1], 0, 0, 0)); on = None
    # ---- one 60 fps clock for everyone (the blink draws share one generator, characters in lineup order)
    allt = [e[0] for a in LINEUP for e in ev[a]]
    if allt:
        k0 = int(np.floor(min(0.0, min(allt)) * FPS)) - 1; k1 = int(np.ceil(max(allt) * FPS)) + 60
        for a in LINEUP: AS.order_events(ev[a])
        pos = {a: 0 for a in LINEUP}
        mouth = {a: {} for a in LINEUP}; brow = {a: {} for a in LINEUP}; lid = {a: {} for a in LINEUP}; blink = {a: np.zeros(k1 - k0) for a in LINEUP}; nblink = {a: 0 for a in LINEUP}; free = {a: 0 for a in LINEUP}
        for k in range(k0, k1):
            t = k / FPS
            for a in LINEUP:
                f = sims[a]; E = ev[a]
                while pos[a] < len(E) and E[pos[a]][0] <= t + 1e-9:
                    _t, _o, kind, x = E[pos[a]]; pos[a] += 1
                    if kind == "lip": f.set_lip(x[0])
                    elif kind == "pre": f.preset_start(*x)
                    elif kind == "pend": f.preset_end(*x)
                    elif kind == "sup": f.suppress_blink(x)
                f.update(1.0); free[a] += f.blink_on and not f.mask & 2
                for an in f.list:
                    if an.out <= 0: continue
                    kv = curves[a].get(an.id)
                    v = an.out * (AS.clip_value(kv, an.time) if kv else 1.0)
                    if an.id in SIM_MOUTH:
                        idx, kk = SIM_MOUTH[an.id]
                        mouth[a].setdefault(idx, np.zeros(k1 - k0))[k - k0] += v * kk
                    elif an.id in BROW:
                        brow[a].setdefault((BROW[an.id], an.id - 1000), np.zeros(k1 - k0))[k - k0] += v   # per clip (BROW_K)
                    elif an.id in LID:
                        idx, lv = LID[an.id]
                        lid[a].setdefault(idx, np.zeros(k1 - k0))[k - k0] += v * lv
                    elif (f.blinks and an is f.blinks[-1][2]) or an.id == 1100:   # the blink generator's blink (during a wink
                        blink[a][k - k0] += v           # the one-eye blink 1304 / 1305: the winked eye is shut already, SIFAS
                        # has whole-eye shapes: the close shape), and a preset's own clip 100, which plays once like it (12-09:
                        # it was an E line held for the whole preset, 11042 Ruby 98.47-98.82 s half-shut where the arcade blinks
                        # once in 0.17 s, notes/overnight/agents_1209/eyedbg). _blink drops an earlier 1100 before its own, so
                        # the two never add up.
        for a in LINEUP:
            cid = "c%d" % key_of[a]
            for idx in sorted(mouth[a]):
                for ta, tb, va, vb in AS.segments(list(np.minimum(mouth[a][idx], 1.0)), k0 / FPS, 1 / FPS):
                    out.append(("L", cid, ta, tb, idx, va, vb, 0))
            for idx, clip in sorted(brow[a]):
                bk = BROW_K.get(a, {}).get(clip, 1.0) if key_of[a] == sid(a) else 1.0
                for ta, tb, va, vb in AS.segments(list(np.minimum(brow[a][idx, clip], 1.0)), k0 / FPS, 1 / FPS):
                    out.append(("B", cid, ta, tb, idx, va * bk, vb * bk, clip, bk))
            for idx in sorted(lid[a]):
                for ta, tb, va, vb in AS.segments(list(np.minimum(lid[a][idx], 1.0)), k0 / FPS, 1 / FPS):
                    out.append(("H", cid, ta, tb, idx, va, vb, 0))
            for ta, tb, va, vb in AS.segments(list(np.minimum(blink[a], 1.0)), k0 / FPS, 1 / FPS):
                out.append(("K", cid, ta, tb, 1, va, vb, 0))
            nblink[a] = len(sims[a].blinks)
        check["blinks"] = {str(key_of[a]): nblink[a] for a in LINEUP}
        check["blink_free_s"] = {str(key_of[a]): round(free[a] / FPS, 1) for a in LINEUP}   # time the blink timer runs
os.makedirs(OUT, exist_ok=True)
# Only characters with a SIFAS model (arcade id < 20, nomv_list.py's rule) get face lines: FaceRig drives SIFAS faces only. Saint
# Snow (c111 / c112) play as HD girls whose lips and expressions are baked into their .arch (hd_export.py), so their lines
# here were never read (A4 follow-up, 2026-11-24). Their eye look-at lines (C / G / S) stay: ArcHd plays them on the HD eyes.
nomodel = sorted({"c%d" % key_of[a] for a in LINEUP if a > 20})   # by arcade id: the key may be a stand-in SIFAS id (7th arg)
if nomodel: check["no_sifas_model_dropped"] = {c: sum(r[1] == c and r[0] in "ELKBH" for r in out) for c in nomodel}
out = [r for r in out if not (r[0] in "ELKBH" and r[1] in nomodel)]
FMT = {"E": "%s %s %.4f %.4f %d %.3f %.3f %.3f\n", "L": "%s %s %.4f %.4f %d %.4f %.4f %d\n", "K": "%s %s %.4f %.4f %d %.4f %.4f %d\n",
       "B": "%s %s %.4f %.4f %d %.4f %.4f %d %.4f\n", "H": "%s %s %.4f %.4f %d %.4f %.4f %d\n",
       "G": "%s %s %.4f %.4f %d %d %d %.3f\n", "S": "%s %s %.4f %.4f %.3f %.3f %d %d\n", "T": "%s %s %.4f %.4f %.4f %d %d %d\n", "C": "%s %s %.6f %.6f %.6f %.6f %d %d\n"}
order = "CELKBHGST"
out.sort(key=lambda r: (order.index(r[0]), r[1], r[2] if r[0] != "C" else 0))
with open(f"{OUT}/face_{SONG}.txt", "w") as f:
    for r in out: f.write(FMT[r[0]] % r)
check.update({"%s_lines" % n: sum(r[0] == c for r in out) for c, n in (("E", "eye"), ("L", "mouth"), ("K", "blink"), ("B", "brow"), ("H", "light_lid"), ("G", "look"), ("S", "look_sens"), ("T", "teary"))})
json.dump(check, open(f"{OUT}/face_check.json", "w"), indent=1)
print(json.dumps(check))
