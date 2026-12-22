"""Show data of an arcade (ll3) stage for the player's arcade-stage show (ArcStageShow.cs, switch -arcstage): the stage's gimmick
table, its motion.pac clips, the node rest poses, the member colour tables, and one song's stage cues.

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/tools/arc_stage_show.py <stage, e.g. st104> <music, e.g. 1430>
           <player live id, e.g. 91430> <out dir> [--partner <arcade girl id>] [--offset <s>]
       ... arc_stage_show.py song <music> <player live id> <out dir> [--partner <id>] [--offset <s>]
       ... arc_stage_show.py stage <stage> <out dir>
Pair form: writes <out>/<stage>/show.json (stage), <out>/<stage>/cues_<live>.json and dofstage_<music>.txt (song on that stage).
Song form: <out>/songs/cues_<live>.json (the same cues without the stage, plus group / gate / slots for the picker) and
dofsong_<music>.txt (the song's flare lines, colour left to the stage) with the flare PNGs: one file set per song for every stage.
Stage form: <out>/<stage>/stagelink.json (stage table rows, stage DOF line, flare colours by stage id, gate rows / slots).
The player takes a stage's own cues_<live>.json / dofstage_<music>.txt when there is one, else composes the same from the song
form and stagelink.json (ArcStageShow.Attach, ArcStageModel.DofLines; notes/arcade_stage/README.md "Any song on any stage").
Read only on the game data; never into unity/Build (the player reads the folder through -arcstagedir, next to
arc_stage_export.py's arcstage.json).
--partner: the girl colour code 1 stands for (ll3.exe FUN_140255640: the player's partner, Stage +0x308 / +0x30c); default the
song's stage-position-4 girl from s_music_datas, the player's slot as the viewer sets it up (hooked, see main). --offset: arcade = SIFAS + offset
(notes/arcade_test/batch/audio/offsets.csv, 0 for an arcade-only song). The group type (FUN_140255640: 0 = codes 11-19 are
girls 1-9, 1 / 2 = Aqours / Saint Snow) is the song's s_music_datas +0x10 (traced, music_group); --muse / --aqours override it
(test only; before 2026-12-01 --muse was given by hand).

Traced (ll3.exe, Ghidra via tools/gh.sh, notes/arcade_stage/README.md "Show"):
  gimmick_data.gmk s_gimmick_datas rows (0x70 bytes) are copied to the GimmickObject at +0xd0 (row +X = object +0xd0+X):
    +0 id, +4 gate1 (skill gate, FUN_140260850), +8 gate2 (record 299 gate, FUN_14013f6e0), +0xc group (= the event slot of
    receive_gimmickEvent, FUN_140260730 matches object +0xdc), +0x10 u16 head / monitor index (+0xe0), +0x12 u16 light sub
    filter (+0xe2, LightGimmickTraverser FUN_14013fc80), +0x18 name, +0x20 type (1 anim, 2 laser, 3 spot, 4 effect, 6 monitor /
    cyalume), +0x28 anim name (type 3: prefix, main motion prefix+"04", else the name itself (no "04" clip), sub motions +"01".."03", FUN_140260c10 / 25f570),
    +0x30 colour code (+0x100), +0x31 tint mode (+0x101, FUN_140257290: 0 emission x s_imageColorEmission, 1 modifier =
    that colour, 2 both, 3 none), +0x38 attach node, +0x44.. spot volume params (FUN_140257a20 -> FUN_14025d630), +0x58 ef id,
    +0x68 motion mode (+0x138 -> +0x248: 0 once, else loop; 2 = finish the clip after the time is up, FUN_140256450),
    +0x69 on at stage load (FUN_140263b10: +0x139 == 1 -> started with duration 0 = no end), +0x6a keep colour (+0x13a).
  receive_gimmickEvent FUN_14013f8b0: slot per type (0xC9 group p0 0..6; 0xCA p0 1..11 +60; 0xCB 8; 0xCC p4 1..11 +44; 0xCD 10;
    0xCE 33; 0xCF p0 1..5 +11; 0xD0 11; 0xD2 17+p1+4p0; 0xD4 25+p1+4p0), duration (ms(len) if len > threshold frames else 0)
    + 34 ms (hooked on 1430: notes/arcade_decomp/hook/lighttrace.log). Track sub 1 plays while the controller flag +0x1d is 0,
    sub 2 once it is 1: the flag latches at the first record where Context +0x60 -> +0x2c != 0 and Context +0x28 -> +0xa0 >=
    Context +0x8 -> +0x11c. Hooked on the real arcade (notes/arcade_stage/README.md "Timeline branch"): +0x60 is the
    AppealTimeController (+0x2c != 0 while the final appeal, chart slot 9, plays), +0x28 the Scorer (+0xa0 counts the members'
    appeals, + s_CommonParam +0x118 each), +0x8 s_CommonParam (+0x11c the threshold). Both tracks are exported ("track": 1 /
    2) with the appeals ("appeals": frame, slot, len) and the two params ("appealStep", "appealNeed"); ArcStageShow takes the
    branch at the final appeal's frame when the appeals before it reach the threshold (1430: 9 x 1 >= 9, track 2 from 88.56 s).
    Hooked (stghook mode 2): the switch frame is the first frame where the sub-2 track differs from sub 1 (1430: 4971, 1900: 4200);
    the first sub-2 record's frame is also written as "latch" (information; the player decides from the appeals).
    The appeals are those of the played live's difficulty chart (getResourceScore FUN_1401340b0 formats score_%04d_%02d from
    the s_live_datas row of the live; the viewer plays <music>001 = difficulty 1): hooked on 1180001 (final appeal 4283 of
    chart 01, flag 1 at the next record 4284) and 500001 (final 4635 of chart 01, after the records of 4630: track 2 never
    plays), stghook mode 6 (notes/arcade_stage/work/branch1180).
Clips: bmarc BMA chunks ANSK (node TRS: pid 0 t, 2 s, 3 q xyzw), ANMT (material pid 4 / 5 UV offset, 6 alpha byte, 9 modifier
rgb bytes, 10 emission rgb; FUN_14031d2c0), ANVS (pid 11 visibility); keys (f32 frame, u32 value offset, u32 interp: 0 linear,
1 bezier, 2 step). Bezier (st019): vec3 / scalar keys hold [value, in, out] and evaluate the cubic in the normalized key time
(FUN_14031d5e0 / FUN_14031cdf0, linear when the keys are <= 1 frame apart); quaternions (FUN_14034de90) slerp for 0 and 1 (nlerp
when the keys are <= 1 frame apart). All tracks are kept, rest-constant ones too: a removed motion leaves its last values (FUN_1402e6550 only
unlinks it), so a later clip writing the rest pose matters; single-key tracks are written at every evaluation (FUN_14031d2c0 with the stage player +0x61 = 1, traced 12-08).
"""
import json
import math
import os
import re
import struct
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [(__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"),
                os.path.join(HERE, "..", "..", "arcade_test", "hd_chars", "scripts"),
                os.path.join(HERE, "..", "..", "..", "tools", "arcade", "batch"),
                os.path.join(HERE, "..", "..", "..", "tools", "arcade", "stage_port")]   # the stage_port copy in this repo (12-13)
from arcshade import walk  # noqa: E402
from bmar_dump import chunks, parse  # noqa: E402
from pac_list import parse_arc  # noqa: E402
import btl  # noqa: E402
import pac_syms  # noqa: E402

G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")
GIMMICK_TYPES = set(range(0xC9, 0xD5)) | {299}   # 299: gate2 rows (FUN_14012a8f0 -> FUN_14013f6e0)


def f32(x):
    return float(np.float32(x))


def quat_of_euler(r):
    """rest rotation Rz Ry Rx (bmar_dump.local_matrix) as a quaternion x y z w"""
    rx, ry, rz = r
    cx, sx, cy, sy, cz, sz = math.cos(rx), math.sin(rx), math.cos(ry), math.sin(ry), math.cos(rz), math.sin(rz)
    Rz = np.array([[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]]); Ry = np.array([[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]])
    Rx = np.array([[1, 0, 0], [0, cx, -sx], [0, sx, cx]])
    m = Rz @ Ry @ Rx
    w = math.sqrt(max(0.0, 1 + m[0, 0] + m[1, 1] + m[2, 2])) / 2
    x = math.sqrt(max(0.0, 1 + m[0, 0] - m[1, 1] - m[2, 2])) / 2
    y = math.sqrt(max(0.0, 1 - m[0, 0] + m[1, 1] - m[2, 2])) / 2
    z = math.sqrt(max(0.0, 1 - m[0, 0] - m[1, 1] + m[2, 2])) / 2
    x = math.copysign(x, m[2, 1] - m[1, 2]); y = math.copysign(y, m[0, 2] - m[2, 0]); z = math.copysign(z, m[1, 0] - m[0, 1])
    return [x, y, z, w]


def nodes_of(b, model):
    parts = {t: b[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b[8:])}
    p = parts["BML"]
    cs = lambda o: p[o:p.index(b"\0", o)].decode("latin1") if o else None  # noqa: E731
    parents = [cs(struct.unpack_from("<QQ", body, 0)[1]) for tag, body in chunks(p) if tag == "NODE"]
    idx = {}
    for i, n in enumerate(model["nodes"]):
        idx.setdefault(n["name"], i)
    out = []
    for i, n in enumerate(model["nodes"]):
        par = idx.get(parents[i], -1)   # may come after the child (st007 BG_spotlight01): show.json "order" lists parents first
        axis = n["name"] == "bml_axisNode"   # the exporter's world space skips it (Z-up model space, arc_stage_export.worlds)
        out.append(dict(name=n["name"], parent=par, axis=int(axis), t=list(n["t"]), q=quat_of_euler(n["r"]), s=list(n["s"])))
    if not any(n["axis"] for n in out):
        # no bml_axisNode (st019: modelled Y-up, its geometry stands upright without the axis rotation): the export's Z-up model
        # space is the arcade world turned by Rx(+90) (arc_stage_export.worlds), here one extra root node holding that turn
        for n in out:
            if n["parent"] < 0:
                n["parent"] = len(model["nodes"])
        out.append(dict(name="(model space, no bml_axisNode)", parent=-1, axis=0, t=[0.0, 0.0, 0.0], q=quat_of_euler((math.pi / 2, 0, 0)), s=[1.0, 1.0, 1.0]))
    return out


def clip(b, name, rest):
    parts = {t: b[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b[8:])}
    assert list(parts) == ["BMA"], (name, list(parts))
    p = parts["BMA"]
    body = dict(chunks(p))
    fps, frames = struct.unpack_from("<2f", body["ANHD"], 4)
    out = dict(name=name, frames=frames, nodes=[], mats=[], vis=[])
    dropped = 0
    for tag, dest in (("ANSK", "nodes"), ("ANMT", "mats"), ("ANVS", "vis")):
        if tag not in body:
            continue
        table, count = struct.unpack_from("<QH", body[tag], 0)
        for i in range(count):
            nm_o, chans, _h, nchan = struct.unpack_from("<QQII", p, table + 24 * i)
            nm = p[nm_o:p.index(b"\0", nm_o)].decode("utf-8")
            for j in range(nchan):
                keys, values, nkeys, pid = struct.unpack_from("<QQII", p, chans + 24 * j)
                n = 4 if (tag == "ANSK" and pid == 3) else 1 if (tag == "ANVS" or pid in (4, 5, 6, 7, 13, 14)) else 3
                fr, vals, it, hnd = [], [], [], []
                # channel +0x14 byte = component code, +0x15 = element code (FUN_14031cf50: counts DAT_140725478, sizes
                # DAT_140725468 = 4 for code 0); every track here is f32 (+0x15..+0x17 = 0)
                assert pid < 0x100, (name, nm, hex(pid), "non-f32 channel")
                for k in range(nkeys):
                    f, off, ip = struct.unpack_from("<fII", p, keys + 12 * k)
                    assert ip in (0, 1, 2), (name, nm, pid, "interp", ip)
                    fr.append(f); it.append(ip); vals += list(struct.unpack_from("<%df" % n, p, values + off))
                    # bezier (1): the key's value block is [value n, in n, out n] (FUN_14031d5e0 / FUN_14031cdf0: P1 = key0 at
                    # byte b19 + 4 b18 = out, P2 = key1 at byte b19 = in, b18 = n, b19 = 4 n); quaternions (pid 3, FUN_14034de90)
                    # store no handles and treat 1 as linear (slerp)
                    has = ip == 1 or (k > 0 and it[k - 1] == 1)
                    hnd += list(struct.unpack_from("<%df" % (2 * n), p, values + off + 4 * n)) if has and not (tag == "ANSK" and pid == 3) else [0.0] * (2 * n)
                if tag == "ANSK":
                    assert pid in (0, 2, 3), (name, nm, pid)
                    r = rest.get(nm)
                    if r is not None:
                        ref = r["t"] if pid == 0 else r["s"] if pid == 2 else r["q"]
                        same = all(np.allclose(vals[k * n:k * n + n], ref, atol=1e-5) or
                                   (pid == 3 and np.allclose([-x for x in vals[k * n:k * n + n]], ref, atol=1e-5))
                                   for k in range(nkeys))
                        if same:
                            dropped += 1
                    # a non-uniform animated scale can shear a mesh matrix (st106 / 008 / 013 / 014 / 017): ArcStageShow.SetSheared
                    # splits such a matrix over two Transforms
                rec = dict(target=nm, pid=pid, n=n, f=fr, v=[f32(x) for x in vals], step=[int(x == 2) for x in it])
                if 1 in it and not (tag == "ANSK" and pid == 3):
                    offs = [struct.unpack_from("<fII", p, keys + 12 * k)[1] for k in range(nkeys)]
                    assert all(b - a == 12 * n for a, b in zip(offs, offs[1:])), (name, nm, pid, "bezier keys without [v, in, out] blocks")
                    rec["bez"] = [int(x == 1) for x in it]; rec["h"] = [f32(x) for x in hnd]   # per key: in n, out n
                out[dest].append(rec)
    return out, dropped


def gimmicks(d):
    s = pac_syms.syms(d)
    cs = lambda o: d[o:d.index(b"\0", o)].decode("latin1") if 0 < o < len(d) else ""  # noqa: E731
    off, size = s["s_gimmick_datas"]
    rows = []
    for i in range(size // 112):
        r = d[off + 112 * i: off + 112 * (i + 1)]
        q = struct.unpack_from("<4i", r, 0)
        rows.append(dict(id=q[0], gate1=q[1], gate2=q[2], group=q[3], head=struct.unpack_from("<H", r, 0x10)[0],
                         sub=struct.unpack_from("<H", r, 0x12)[0], name=cs(struct.unpack_from("<Q", r, 0x18)[0]),
                         type=struct.unpack_from("<i", r, 0x20)[0], anim=cs(struct.unpack_from("<Q", r, 0x28)[0]),
                         color=r[0x30], tint=r[0x31], attach=cs(struct.unpack_from("<Q", r, 0x38)[0]),
                         vol=[f32(x) for x in struct.unpack_from("<3f", r, 0x44)], volb=[r[0x50], r[0x51], r[0x52], r[0x53]],
                         ef=struct.unpack_from("<i", r, 0x58)[0], mode=r[0x68], onload=r[0x69], keep=r[0x6a]))
    return rows


def color_tables():
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.startswith("character_params"):
            s = pac_syms.syms(p)
            def f4(sym):
                o, z = s[sym]; return [f32(x) for x in struct.unpack_from("<%df" % (z // 4), p, o)]
            def b4(sym):
                o, z = s[sym]; return [x / 255.0 for x in p[o:o + z]]
            # FUN_1400bc5c0: s_imageColorEmission / ParticleEmission / MonitorEffect are 16-byte float4 rows, the others u32 rgba
            return dict(emission=f4("s_imageColorEmission"), spot=b4("s_imageColorSpotlight"), laser=b4("s_imageColorLaserbeam"),
                        image=b4("s_imageColor"))
    raise SystemExit("no character_params in common.pac.arcade")


def score_clock(files, music):
    """tick0 (s), light threshold frames (arc_stage.py: _thr) and the first tempo (bpm) of the note charts"""
    t0s, thr, bpm = set(), set(), set()
    for n, p in files.items():
        nm = n.split("/")[-1]
        if not (nm.startswith("score_%s_0" % music) and nm.endswith("_ch1.scd") and p[:4] == b"Scor"):
            continue
        t0s.add(struct.unpack_from("<i", p, 0x14)[0])
        cnt, tpb = struct.unpack_from("<I", p, 8)[0], struct.unpack_from("<I", p, 0x10)[0]
        t2 = [struct.unpack_from("<HHIIIII", p, 0x40 + 32 * k)[2:4] for k in range(cnt)]
        t2 = [(tk, us) for (tk, us), k in zip(t2, range(cnt)) if struct.unpack_from("<H", p, 0x42 + 32 * k)[0] == 2]
        tick = tpb // 4; base = 0.0; sec = []
        for i, (tk, us) in enumerate(t2):
            sec.append((tk, base, us / tpb))
            if i + 1 < len(t2): base += (t2[i + 1][0] - tk) * us / tpb
        tk, bs, upt = [x for x in sec if x[0] <= tick][-1]
        ms = int(float(np.float32(np.float32(tick - tk) * np.float32(upt) + np.float32(bs))) / 1000 + 0.5)
        thr.add(int(np.floor(np.float32(np.float32(ms) / np.float32(1000.0) * np.float32(60.0)))))
        bpm.add(round(60e6 / t2[0][1], 4))
    t0s = sorted(t0s)
    assert t0s and t0s[-1] - t0s[0] <= 1000 / 60 and len(thr) == 1 and len(bpm) == 1, (t0s, thr, bpm)
    return t0s[len(t0s) // 2] / 1000, thr.pop(), bpm.pop()


def appeals(files, music):
    """the song's appeals per difficulty chart from channel 5 (type-0 entries, slot = pitch - 60, 9 = the final appeal):
    sorted (frame, slot, len frames); frame = floor(ms * 60 / 1000), whole ms through the chart's tempo map as score_clock. Hooked on
    1430 (stagetrace): the members' appeals at frames 1542 / 2571 / 3600 (three slots each), the final one at 4971."""
    out = {}
    for n, p in files.items():
        nm = n.split("/")[-1]
        if not (nm.startswith("score_%s_0" % music) and nm.endswith("_ch5.scd") and p[:4] == b"Scor"):
            continue
        cnt, tpb = struct.unpack_from("<I", p, 8)[0], struct.unpack_from("<I", p, 0x10)[0]
        e = [struct.unpack_from("<HHiiiiii", p, 0x40 + 32 * k) for k in range(cnt)]
        t2 = [(x[2], x[3]) for x in e if x[1] == 2]
        sec, base = [], 0.0
        for i, (tk, us) in enumerate(t2):
            sec.append((tk, base, us / tpb))
            if i + 1 < len(t2): base += (t2[i + 1][0] - tk) * us / tpb

        def fr(tick):
            tk, bs, upt = [x for x in sec if x[0] <= tick][-1]
            m = int(float(np.float32(np.float32(tick - tk) * np.float32(upt) + np.float32(bs))) / 1000 + 0.5)   # whole ms
            return int(np.floor(np.float32(np.float32(m) / np.float32(1000.0) * np.float32(60.0))))
        out[nm] = sorted((fr(x[2]), x[3] - 60, fr(x[2] + x[5]) - fr(x[2])) for x in e if x[1] == 0)
    return out


def appeal_param():
    """s_CommonParam (live_params.bin; the global at Context +0x8): +0x118 the Scorer's step per member appeal, +0x11c the
    branch threshold (1430 run: 1 and 9)"""
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.startswith("live_params"):
            o, _z = pac_syms.syms(p)["s_CommonParam"]
            return struct.unpack_from("<2i", p, o + 0x118)
    raise SystemExit("no live_params in common.pac.arcade")


def live_difficulty(live):
    """s_live_datas (live_datas.bin, 0x110-byte rows: +0 live id, +4 music, +8 difficulty): the difficulty of a live, i.e. the
    chart it plays. ll3.exe getResourceScore FUN_1401340b0 loads score_%04d_%02d_ch%d with [ResourceManager +0x1b8] +4 / +8, the
    row of the live being played (hooked on 1180001: +0 1180001, +4 1180, +8 1; notes/arcade_stage/README.md "Timeline branch")"""
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.startswith("live_datas"):
            o, z = pac_syms.syms(p)["s_live_datas"]
            for k in range(o, o + z - 0x10f, 0x110):
                lid, mus, dif = struct.unpack_from("<3i", p, k)
                if lid == int(live):
                    return mus, dif
    raise SystemExit("live %s not in s_live_datas" % live)


# the live the viewer plays for a song (its catalog lists <music>001 only; every hook and capture of the project ran on those)
VIEWER_LIVE = 1


def music_row(music):
    """s_music_datas (live_datas.bin, 0xC8-byte rows, +0 music id): +0x10 the song's group (0 mu's, 1 Aqours, 2 Saint Snow),
    +0x18 member count, +0x1c.. the members' girl ids by stage position (1430: 17 19 18 15 11 12 13 16 14)"""
    for tag, name, p in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()):
        if name.startswith("live_datas"):
            o, z = pac_syms.syms(p)["s_music_datas"]
            for k in range(o, o + z - 0xC7, 0xC8):
                if struct.unpack_from("<i", p, k)[0] == int(music):
                    n = struct.unpack_from("<i", p, k + 0x18)[0]
                    return list(struct.unpack_from("<%di" % n, p, k + 0x1c)), struct.unpack_from("<i", p, k + 0x10)[0]
    raise SystemExit("music %s not in s_music_datas" % music)


def lineup(music):
    return music_row(music)[0]


def music_group(music):
    """the group type of every live of this song in the arcade (Stage +0xf0, FUN_140255640): the stage row's kind
    (s_stage_datas +0x18, copied by FUN_14025f1b0), and the stage select offers only the rows whose kind is the player's group
    mode (1e0d10: [mode +0x69ebc] == row +0x18), the song select only the songs whose s_music_datas +0x10 is that mode
    (10d8f2), so the kind always equals the song's +0x10"""
    return music_row(music)[1]


def slot(ty, p):
    """ArcStageShow.Slot (FUN_14013f8b0): the gimmick group a record addresses, -1 dropped (299 has no slot)"""
    if ty == 0xC9: return -1 if p[0] > 6 else p[0]
    if ty == 0xCA: return -1 if p[0] < 1 or p[0] > 11 else p[0] + 0x3c
    if ty == 0xCB: return 8
    if ty == 0xCC: return -1 if p[4] < 1 or p[4] > 11 else p[4] + 0x2c
    if ty == 0xCD: return 10
    if ty == 0xCE: return 0x21
    if ty == 0xCF: return -1 if p[0] < 1 or p[0] > 5 else p[0] + 0xb
    if ty == 0xD0: return 11
    if ty == 0xD2: return -1 if p[0] > 1 or p[1] > 3 else 0x11 + p[1] + 4 * p[0]
    if ty == 0xD4: return -1 if p[0] > 1 or p[1] > 3 else 0x19 + p[1] + 4 * p[0]
    return -1


def stage_files(st):
    return dict(walk(open(f"{G}/stage/{st}.pac", "rb").read()))


def show_of(st, files):
    """show.json of a stage (gimmick table, motion clips, nodes, colour tables); SystemExit for a stage without gimmick data"""
    mk = next(k for k, v in files.items() if k.startswith("/model.pac/") and v[:8] == b"BMAR104\0")
    model = parse(files[mk])
    nodes = nodes_of(files[mk], model)
    norder, seen = [], set()

    def visit(i):
        if i in seen:
            return
        seen.add(i)
        if nodes[i]["parent"] >= 0:
            visit(nodes[i]["parent"])
        norder.append(i)
    for i in range(len(nodes)):
        visit(i)
    rest = {n["name"]: n for n in nodes}
    clips, dropped = [], 0
    for k, v in sorted(files.items()):
        if k.startswith("/motion.pac/") and v[:8] == b"BMAR104\0":
            c, d = clip(v, k.split("/")[-1].rsplit(".", 1)[0], rest)
            clips.append(c); dropped += d
    missing = sorted({t["target"] for c in clips for t in c["nodes"]} - set(rest))
    mats = {m[0] for m in model["materials"]}
    dup = sorted({m[0] for m in model["materials"] if [x[0] for x in model["materials"]].count(m[0]) > 1})
    mmiss = sorted({t["target"] for c in clips for t in c["mats"]} - mats)
    mdup = sorted({t["target"] for c in clips for t in c["mats"]} & set(dup))
    if "/data.pac/gimmick_data.gmk" not in files:
        raise SystemExit("no gimmick_data.gmk in %s.pac: no stage show (st090 / st190 / st290 have no s_stage_datas row; notes/arcade_stage/gen/stage_table.py)" % st)
    rows = gimmicks(files["/data.pac/gimmick_data.gmk"])
    cols = color_tables()
    # the player's materials are arc_stage_export.py's, one per model material in first-draw order; the arcade looks a clip's
    # material up by name, first match in model order (FUN_1402e6140, linear search)
    order = []
    for _node, _mi, ma in model["draws"]:
        if ma not in order:
            order.append(ma)
    show = dict(v=1, stage=st, nodes=nodes, order=norder, clips=clips, gimmicks=rows, emission=cols["emission"], spot=cols["spot"],
                laser=cols["laser"], image=cols["image"], matModel=order, modelMats=[m[0] for m in model["materials"]])
    print(f"{st}: {len(nodes)} nodes, {len(clips)} clips ({sum(len(c['nodes']) for c in clips)} node tracks, "
          f"{sum(len(c['mats']) for c in clips)} material tracks, {sum(len(c['vis']) for c in clips)} visibility tracks; "
          f"{dropped} node tracks at the rest pose), {len(rows)} gimmicks")
    if missing: print("  clip nodes not in the model (no effect):", missing)
    if mmiss: print("  clip materials not in the model (no effect):", mmiss)
    if mdup: print("  animated materials with duplicate names (all copies driven):", mdup)
    return show


def song_cues(music, live, opt):
    """the song's stage cues (everything of a cues file but the stage: they do not depend on the stage, the arcade dispatches the
    song's scene_stage records through the chosen stage's gimmick table) and the song's live pac files"""
    # the stock file when a port build is installed (0020 and 1330: <music>.pac is the stage port's, lovelivePS4/stage_port,
    # with its own flare records; arc_dof.py reads the same way)
    pac = f"{G}/live/{music}/{music}.pac"
    lfiles = dict(walk(open(pac + ".arcade" if os.path.exists(pac + ".arcade") else pac, "rb").read()))
    tick0, thr, bpm = score_clock(lfiles, music)
    off = float(opt.get("--offset", 0.0))
    cues, subs, dress = [], {1: [], 2: []}, []
    for k, b in lfiles.items():
        if "scene_stage" not in k or b[:4] != b"BTL\0":
            continue
        t = btl.parse(b)
        for tr in t["tracks"]:
            if tr["kind"] != 3 or tr["sub"] not in subs:
                continue
            for fl, ri in tr["pairs"]:
                if fl != 1:
                    continue
                s, d, ty, pay, _z = t["recs"][ri]
                if ty in GIMMICK_TYPES:
                    subs[tr["sub"]].append((s, d, ty, bytes(pay)))
        # dress event 16.1.70 (StageCharacterController receive_dressEvent 13edd0 / receive_dressEventFinished 13ee10 ->
        # 13e1f0 / 13e280): at the record's start every girl's illumination entries fade to 1 over payload s8 +0 frames, at
        # its end (start + length) to 0 over s8 +1 frames; < 0 = 10 frames (0x752e90). The entries are the materials of the
        # outfit's dress_data s_illumination_data (cbca0 -> cc150; only d106 has one, gen/dress_illum.py).
        for tr in t["tracks"]:
            if tr["kind"] != 16:
                continue
            for fl, ri in tr["pairs"]:
                s, d, ty, pay, _z = t["recs"][ri]
                if fl == 1 and ty == 70:
                    p8 = struct.unpack_from("<2b", bytes(pay), 0)
                    dress.append(dict(t=round(s / 60 + tick0 - off, 6), end=round((s + d) / 60 + tick0 - off, 6), frame=s, len=d,
                                      fin=p8[0], fout=p8[1]))
    # sub 1 / sub 2 (FUN_14013f8b0 with the controller flag +0x1d): both tracks are exported ("track": 1 / 2, 299 records too) and
    # ArcStageShow switches from track 1 to track 2 at the hooked condition (see the docstring); the sub-2 track holds records from
    # the switch frame on only (1430: 4971, 1900: 4200), its first record's frame is written as "latch"
    latch = min(r[0] for r in subs[2]) if subs[2] else None
    for sub, recs in subs.items():
        for s, d, ty, pay in recs:
            # FUN_14013f8b0: ms = int(frames / 60 * 1000) in float32; the length counts above the threshold only; + 34 ms
            ms = int(np.float32(np.float32(d) / np.float32(60.0) * np.float32(1000.0))) if d > thr else 0
            cues.append(dict(t=round(s / 60 + tick0 - off, 6), dur=(ms + 34) / 1000, type=ty, frame=s, len=d, pay=list(pay), track=sub))
    cues.sort(key=lambda c: (c["t"], c["frame"]))
    codes = sorted({c["pay"][2] for c in cues if c["type"] == 0xC9} | {x for c in cues if c["type"] == 0xD4 for x in c["pay"][19:29]})
    # the partner (Stage +0x308 = participant[player] +0x48, 13ebf0 case 9): the participant slots sit on the stage positions 4 5
    # 3 7 8 6 1 2 0 and the player is slot 0 (hooked: 1430001 -> 11, 20001 -> 7, 1320001 / 1900001 -> 0, the position-4 girl or 0
    # when the song has fewer members); --partner overrides
    mem, group = music_row(music)
    partner = int(opt["--partner"]) if "--partner" in opt else (mem[4] if len(mem) > 4 else 0)
    # group type (FUN_140255640, Stage +0xf0): the song's group, see music_group; --muse / --aqours override it (test only)
    muse = 1 if "--muse" in opt else 0 if "--aqours" in opt else int(group == 0)
    aps = appeals(lfiles, music)
    step, need = appeal_param()
    # the appeals of the chart the live plays: the arcade loads the charts of the played live's difficulty (getResourceScore
    # FUN_1401340b0: score_%04d_%02d with the s_live_datas row's music and difficulty) and its AppealTimeController (vtable
    # 72d9d0 slot 9, FUN_1401281c0, dispatched from 127c82) gets that chart's appeals: the final one sets +0x2c, and the flag
    # +0x1d latches at the first record from then on (13f8b0 / 13f6e0 evaluate it per record). The difficulty charts may differ
    # (0200, 0280, 0500, 0700, 1180), so the branch depends on the difficulty; the viewer plays <music>001 (difficulty 1 for
    # every song), hooked on 1180001 (stghook mode 6, notes/arcade_stage/README.md "Timeline branch"): charts of difficulty 1,
    # appeal events at chart 01's frames, the final at 4283, the flag 1 at the next record (4284).
    _m, dif = live_difficulty(int(music) * 1000 + VIEWER_LIVE)
    pre = "score_%s_%02d_" % (music, dif)
    played = [k for k in aps if k.startswith(pre)]
    if len(played) != 1:
        raise SystemExit("no single ch5 chart of difficulty %d (live %d): %s" % (dif, int(music) * 1000 + VIEWER_LIVE, sorted(aps)))
    def decision(v):
        fin = min((f for f, sl, _n in v if sl == 9), default=None)
        return (fin, sum(1 for f, sl, _n in v if sl != 9 and fin is not None and f < fin)) if fin is not None else None
    dec = {k: decision(v) for k, v in sorted(aps.items())}
    if len(set(dec.values())) > 1:
        print("  charts differ on the final appeal %s: using %s (difficulty %d, the viewer's live)" % (sorted(set(dec.values())), played[0], dif))
    aps = {played[0]: aps[played[0]]}
    ap = aps[played[0]]
    song = dict(v=1, music=int(music), live=int(live), tick0=tick0, offset=off, threshold=thr, bpm=bpm,
                partner=partner, muse=muse, latch=latch if latch is not None else -1,
                appeals=[dict(t=round(f / 60 + tick0 - off, 6), frame=f, slot=s, len=n) for f, s, n in ap],
                appealStep=step, appealNeed=need, cues=cues, dress=sorted(dress, key=lambda r: r["frame"]))
    import collections
    print(f"{music} -> {live}: {len(cues)} cues {dict(collections.Counter(hex(c['type']) for c in cues))}, tick0 {tick0}, "
          f"threshold {thr} frames, bpm {bpm}, colour codes {codes}, partner {partner} (lineup {mem}), group {group}, appeals {[(f, s) for f, s, _n in ap]}, "
          f"step {step} need {need}, sub-2 latch frame {latch}, dress events {len(dress)}")
    return song, lfiles, group


def pair_file(song, st):
    """the per-stage cues file (cues_<live>.json in the stage folder): the song's cues with the stage's id, key order as before"""
    d = dict(v=song["v"], stage=st)
    d.update((k, v) for k, v in song.items() if k != "v")
    return d


def main():
    a = sys.argv[1:]
    opt = {}
    while "--partner" in a or "--offset" in a or "--muse" in a or "--aqours" in a:
        for k in ("--partner", "--offset"):
            if k in a:
                i = a.index(k); opt[k] = a[i + 1]; del a[i:i + 2]
        for k in ("--muse", "--aqours"):
            if k in a:
                a.remove(k); opt[k] = True
    if a and a[0] == "song":     # song <music> <live> <out>: <out>/songs/cues_<live>.json + dofsong_<music>.txt (any stage)
        _m, music, live, out = a
        dest = os.path.join(out, "songs")
        assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
        os.makedirs(dest, exist_ok=True)
        song, lfiles, group = song_cues(music, live, opt)
        gen = dict(v=1, music=song["music"], live=song["live"], group=group,
                   gate=sum(1 for c in song["cues"] if c["type"] == 299),
                   slots=sorted({slot(c["type"], c["pay"]) for c in song["cues"] if c["type"] != 299} - {-1}))
        gen.update((k, v) for k, v in song.items() if k not in gen)
        with open(os.path.join(dest, f"cues_{live}.json"), "w", encoding="utf-8") as f:
            json.dump(gen, f)
        tex, body = dof_song(lfiles, music, dest)
        with open(os.path.join(dest, "dofsong_%s.txt" % music), "w", encoding="utf-8") as fo:
            fo.write("\n".join(["# arc_stage_show.py song: the song's flare lines for any stage (colour @ = the stage's, ArcStageModel.DofLines)",
                                "group %d" % group] + tex + body) + "\n")
        print(f"  songs/cues_{live}.json (group {group}, {gen['gate']} gate records, slots {gen['slots']}), dofsong_{music}.txt: {len(body)} flare lines")
        return
    if a and a[0] == "stage":    # stage <st> <out>: <out>/<st>/stagelink.json (what of the show depends on the stage, any song)
        _s, st, out = a
        dest = os.path.join(out, st)
        assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
        files = stage_files(st)
        if "/data.pac/gimmick_data.gmk" not in files:
            raise SystemExit("no gimmick_data.gmk in %s.pac: no stage show, no stagelink.json" % st)
        os.makedirs(dest, exist_ok=True)
        link = stage_link(st, files)
        with open(os.path.join(dest, "stagelink.json"), "w", encoding="utf-8") as f:
            json.dump(link, f)
        print(f"{st}: stagelink.json rows {[(r['id'], r['kind']) for r in link['rows']]}, {'stage DOF' if link['dof'] else 'no stage DOF'}, "
              f"flare colour rows {[r['id'] for r in link['flare']]}, {link['gate']} gate rows, slots {link['slots']}")
        return
    st, music, live, out = a
    dest = os.path.join(out, st)
    assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
    os.makedirs(dest, exist_ok=True)
    files = stage_files(st)
    show = show_of(st, files)
    with open(os.path.join(dest, "show.json"), "w", encoding="utf-8") as f:
        json.dump(show, f)
    song, lfiles, group = song_cues(music, live, opt)
    link = stage_link(st, files)
    tex, body = dof_song(lfiles, music, dest)
    lines = compose_dof(link, group, tex, body)
    with open(os.path.join(dest, "dofstage_%s.txt" % music), "w", encoding="utf-8") as fo:
        fo.write("\n".join(["# arc_stage_show.py: stage-linked DOF / flare lines for %s (replace the song's own stage / flare lines)" % st] + lines) + "\n")
    print(f"  dofstage_{music}.txt: {'stage DOF' if link['dof'] else 'no stage DOF'}, {len(body)} flare lines (stage id {link_sid(link, group)})")
    with open(os.path.join(dest, f"cues_{live}.json"), "w", encoding="utf-8") as f:
        json.dump(pair_file(song, st), f)


# ---- stage-linked DOF / flare lines (ArcDance.LoadDof): the stage's light_data.lgt dofData and its flare colours (by stage id),
# the song's flare records 100 / 101 and textures. The per-stage dofstage_<music>.txt (pair export) is compose_dof of the two parts;
# the player composes the same from stagelink.json + songs/dofsong_<music>.txt (ArcStageModel.DofLines) for a pair without one.
# Sources as tools/arcade/batch/arc_dof.py: dofData 6 f32 with the strengths clamped 0..1 (FUN_14025f570), the song's
# scene_NNNN_NNN_default records 100 / 101 (kind 0 sub 1), the flare colour of the stage id (live_common camera_env_datas.bin
# s_camera_stage_env_datas, FUN_140142c30 case 100, keyed by the stage id, FUN_140261f30), flare textures from common.pac.arcade
# filter_tex.pac.
def gfmt(x):
    return repr(round(x, 4))


def stage_link(st, files):
    """stagelink.json: the stage table rows of the file (id, kind), the stage DOF line, the flare colour rows of those ids, and
    the rows' cue vocabulary (gate rows answer record 299, FUN_14013f6e0: group -1 and gate2 = payload; slots: the groups the
    slot records address, FUN_140260730), for the picker"""
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "gen"))
    import stage_table
    rows = [dict(id=r["id"], kind=r["kind"]) for r in stage_table.table() if "st%03d" % r["file"] == st]
    dof = None
    lk = [k for k in files if k.endswith("light_data.lgt")]
    if lk:
        sy = pac_syms.syms(files[lk[0]])
        if "dofData" in sy and sy["dofData"][1] >= 24:
            v = list(struct.unpack_from("<6f", files[lk[0]], sy["dofData"][0]))
            v[2] = min(1.0, max(0.0, v[2])); v[5] = min(1.0, max(0.0, v[5]))
            dof = "stage %s" % " ".join(gfmt(x) for x in v)
    colours = flare_colours()
    flare = [dict(id=r["id"], first=colours[r["id"]][1], fids=[i for i, _c in colours[r["id"]][0]], cols=[c for _i, c in colours[r["id"]][0]])
             for r in rows if r["id"] in colours]
    g = gimmicks(files["/data.pac/gimmick_data.gmk"]) if "/data.pac/gimmick_data.gmk" in files else []
    return dict(v=1, stage=st, rows=rows, dof=dof, flare=flare, gate=sum(1 for r in g if r["group"] == -1 and r["gate2"] != -1),
                slots=sorted({r["group"] for r in g if r["group"] != -1}))


def flare_colours():
    """camera_env_datas s_camera_stage_env_datas: stage id -> ([(flare id, colour)], the first entry's colour)"""
    colours = {}
    for _t, n_, m_ in pac_syms.walk(open(G + "/live/common/live_common.pac" + (".arcade" if os.path.exists(G + "/live/common/live_common.pac.arcade") else ""), "rb").read()):
        if n_ == "camera_env_datas.bin":
            off, size = pac_syms.syms(m_)["s_camera_stage_env_datas"]
            for r in range(size // 0x50):
                rid, cnt, ptr = struct.unpack_from("<IIQ", m_, off + 0x50 * r)
                colours[rid] = ([(struct.unpack_from("<I", m_, ptr + 8 * j)[0], m_[ptr + 8 * j + 4:ptr + 8 * j + 8].hex()) for j in range(cnt)],
                                m_[ptr + 4:ptr + 8].hex())
    return colours


def link_sid(link, group):
    """the stage id of a stage file for a song: the row whose kind is the song's group (one file has a row per group: st111 is 111
    for Aqours, 311 for Saint Snow); a file of another group (not offered by the arcade, see music_group) its first row; a file
    without a row (st091, st113, st300) none"""
    rows = link["rows"]
    return next((r["id"] for r in rows if r["kind"] == group), rows[0]["id"]) if rows else None


def link_colour(link, group, fid):
    """FUN_140142c30 case 100: the colour of the flare id in the stage id's row, else the row's first; an id camera_env_datas does
    not list: 0xffffffff"""
    sid = link_sid(link, group)
    row = next((r for r in link["flare"] if r["id"] == sid), None)
    if row is None:
        return "ffffffff"
    return next((c for i, c in zip(row["fids"], row["cols"]) if i == fid), row["first"])


def dof_song(lfiles, music, dest):
    """the song's flare lines: 'flaretex <n> <png>' (PNGs written to dest) and the records with the colour left as '@'"""
    from tex2png import decode
    flares = []
    for k, b in sorted(lfiles.items()):
        if not re.search(r"scene_\d{4}_\d{3}_default", k) or b[:4] != b"BTL\0":
            continue
        t = btl.parse(b)
        for tr in t["tracks"]:
            if str(tr["kind"]) != "0" or str(tr["sub"]) != "1":
                continue
            for fl, ri in tr["pairs"]:
                if fl != 1:
                    continue
                f, _d, kk, pay, _z = t["recs"][ri]
                if kk == 100:
                    flares.append((f, len(flares), 100, struct.unpack_from("<IIffffffiff", pay)))
                elif kk == 101:
                    flares.append((f, len(flares), 101, struct.unpack_from("<If", pay)))
    blend = {0: 0, 1: 4, 2: 2, 3: 3}
    tex, body, lines = {}, [], []
    for f, _i, kk, pv in sorted(flares, key=lambda r: (r[0], r[1])):
        if kk == 101:
            body.append("%d flareoff %d %s" % (f, pv[0], gfmt(pv[1])))
            continue
        fid, tx, stn, x, y, deg, hw, hh, bl, sc, fade = pv
        if bl not in blend:
            continue
        tex[tx] = None
        body.append("%d flare %d %d @ %s %s %s %s %s %s %d %s %s" % (f, fid, tx, gfmt(stn), gfmt(x), gfmt(y), gfmt(deg), gfmt(hw), gfmt(hh), blend[bl], gfmt(sc), gfmt(fade)))
    if tex:
        ft = next((m_ for _t, n_, m_ in pac_syms.walk(open(G + "/common/common.pac.arcade", "rb").read()) if n_ == "filter_tex.pac"), None)
        texs = [(n_, b_) for t_, n_, b_ in pac_syms.walk(ft) if t_ == "tex"] if ft else []
        for n in sorted(tex):
            if 0 <= n < len(texs):
                fn = os.path.splitext(texs[n][0])[0] + ".png"
                decode(texs[n][1]).save(os.path.join(dest, fn))
                lines.append("flaretex %d %s" % (n, fn))
                tex[n] = fn
        body = [" ".join(t[:3] + ["-1"] + t[4:]) if t[1] == "flare" and tex.get(int(t[3])) is None else l for l in body for t in [l.split(" ")]]
    return lines, body


def compose_dof(link, group, tex, body):
    """the stage-linked DOF / flare lines of a stage for a song (ArcStageModel.DofLines does the same in the player)"""
    out = ([link["dof"]] if link["dof"] else []) + tex
    for l in body:
        p = l.split(" ")
        if p[1] == "flare":
            p[4] = link_colour(link, group, int(p[2]))
        out.append(" ".join(p))
    return out


if __name__ == "__main__":
    main()
