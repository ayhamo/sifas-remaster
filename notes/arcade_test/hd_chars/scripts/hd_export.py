"""Arcade HD body + outfit + native dance for the SIFAS MV player (-archd).

Writes <HD_OUT>/c<id>_<outfit>.arch and the colour / shadow-colour PNGs it names. Everything is converted to Unity
space once here, so the player only builds transforms, meshes and plays local rotations:
  arcade model space (Z-up, facing -Y; the bml_axisNode is skipped) -> Unity u = (-x, z, -y)  (same as export_arc.py:
  axis node Z-up->Y-up, then X mirror). Rotations: R' = M R M^T. Translations: t' = M t. Mirror -> triangle winding is
  re-derived from the normals.
Kept meshes: outfit + body skin + head (part 1: hair, face, eyes; hidden with -archdhead sifas) + the *_ef meshes (drawn by
ll3 with their own texture when their offscreen effect is missing: arcshade.dropped). Dropped: the 1-vertex unified_mesh
(UnifiedMeshMat).
Skin: the arcade uses 8 influences; the .arch keeps the 4 largest, renormalised. The full set goes into the sidecar
<arch stem>.skin8.bin (written next to the .arch; ArcHd.cs ReadSkin8, Unity 6 SetBoneWeights, the .arch stays as it was):
  "SKW8" i32 1, i32 nEntries; per skinned mesh that has weight past the 4th influence: i32 mesh index (.arch order), i32 nv,
  i32 nBones (the .arch mesh's bone count), i32 nExtra, nExtra * (i32 node, 16f bindpose row-major) for the palette bones
  only the 5th..8th influences use, nv * 8 i32 slot (into the mesh bones then the extra ones), nv * 8 f32 weight (the
  arcade's own weights, largest first, not renormalised; 0 = unused slot).
Dance: every node the arcade motion (live/<song>/cNN_<song>.pac) animates, local rotation per frame (int16 quaternion) and
local position (float32) for the nodes whose translation is keyed. 60 fps, arcade dance clock (same clock as cNN.arcd).

File ARCH v1 (little endian; str = u8 length + ascii):
  "ARCH" i32 1
  i32 nNodes; per node: str name, i32 parent (-1 = model root), 3f pos, 4f rot xyzw, 3f scale   (bind, local)
  i32 nTex;   per tex: str png file name (same folder)
  i32 nMesh;  per mesh: str name, i32 colTex, i32 sdwTex (-1 none), i32 node (-1 = skinned), i32 nv, i32 nIdx,
              nv*3f pos, nv*3f nrm, nv*2f uv, nIdx*i32 triangles,
              skinned only: i32 nBones, nBones*i32 node index, nBones*16f bindpose (row-major), nv*4 i32 bone slot, nv*4 f32 weight
  i32 frames, f32 fps, i32 nAnim; nAnim * (i32 node, u8 hasPos)
  frames*nAnim*4 i16 rotation (x32767), then frames*nPos*3 f32 position (nPos = anim nodes with hasPos, in order)
v2 adds a part flag per mesh, blendshapes on the face mesh and the face block (clip poses, events, eye nodes).
v3 (only when the dance keys a scale that leaves the bind scale): after the positions, i32 nScl, nScl * i32 anim index,
  frames*nScl*3 f32 local scale (Unity axis order).
Run: bash work/run.sh scripts/hd_export.py
Any character, outfit and song (env; defaults = the original Honoka test): HD_CHAR arcade id (1, 21 Sarah, 22 Leah ...),
HD_OUTFIT (d004), HD_SONG dance + face song (0020), HD_ID SIFAS member id in the file name (= the stand-in slot the player
attaches it to; default the arcade id), HD_LAG face clock: SIFAS t = chart frame / 60 + HD_LAG (1.917 for 0020 on its SIFAS
MV; for an arcade-only song the chart-header lip clock of arc_face.py, face_check.json lip_lag). HD_DANCE: another song's
dance only. Textures are decoded from the game packs (tex2png) unless HD_TEXDIRS lists folders of extracted PNGs (':')."""
import os
import re
import shutil
import struct
import sys

sys.path[:0] = ["/o/work/deps", "/deps", "/t", "/dc", "/o/scripts", "/bp", "/ab"]
import numpy as np  # noqa: E402

import arc_facesim as AS  # noqa: E402   (tools/arcade/batch: the arcade facial module)
import arcshade  # noqa: E402
import btl  # noqa: E402
import export_arc as E  # noqa: E402
from arc_sample import sample_track  # noqa: E402   (tools/arcade/batch: the exe sampler arc_dance.py uses)
from arcade_export import morphs, read_mesh  # noqa: E402
from bmar_dump import chunks, local_matrix, parse  # noqa: E402
from pac_list import parse_arc, unpack_cmp  # noqa: E402

OUT = os.environ.get("HD_OUT", "/dc/out/hd")
ARC = int(os.environ.get("HD_CHAR", "1"))
OUTFIT = os.environ.get("HD_OUTFIT", "d004")
SONG = os.environ.get("HD_SONG", "0020")
DANCE = os.environ.get("HD_DANCE", SONG)   # another song's dance only (faces stay SONG: use -archdhead sifas); no hips cross-check then
SID = int(os.environ.get("HD_ID", str(ARC)))
CC = "c%02d" % ARC
TEXDIRS = [d for d in os.environ.get("HD_TEXDIRS", "").split(":") if d]
DROP = ("Honoka_hair", "Honoka_face", "Honoka_eye", "c01_Honoka_snow_acce")   # head parts (part 1) of the original test
HEAD_MATS = ("face_mt", "HL_mt", "hair_mt")                                  # head parts (part 1) of any character
M = np.array([[-1.0, 0, 0], [0, 0, 1], [0, -1, 0]])

# ---- face inputs
CHAR = ARC
_n, _base = E.find(f"/g/chr/{CC}/{CC}.pac", "mdl")
MOR = morphs(_base)                      # name -> 128x64x4 texture, in BMT order = ANMS morph index
MORPHS = list(MOR.keys())
FPS, LAG = 60.0, float(os.environ.get("HD_LAG", "1.917"))   # SIFAS t = arcade chart frame / 60 + LAG (faces.md)
# Expressions on the arcade clock: HD_XLAG = arc_face.py face_check.json expr_lag (lip clock + LEAD; the SIFAS lip lead does
# not apply to the arcade presets). No default: falling back to HD_LAG would put every expression 0.18 s early.
XLAG = float(os.environ.get("HD_XLAG") or "nan")
if SONG != "-" and XLAG != XLAG:
    sys.exit("HD_XLAG not set: pass face_check.json expr_lag of the song (hd_song.sh does)")
LEAD = 0.18   # the exe's 0xb4 ms: scene_chara records let go that much before their end (12bc30)
MOUTH = range(0, 10)                     # morph groups: 0 default ... 9 happy; 10..27 eyes; 28..44 brows


def livepac(song):
    p = f"/g/live/{song}/{song}.pac.arcade"
    return p if os.path.exists(p) else f"/g/live/{song}/{song}.pac"


def cno(a):   # arcade id -> character number of the lip / expression tracks (arc_face.py)
    return a - 11 if a > 20 else (a - 10 if a > 10 else a)


def btx_index(paths):
    """texture name -> btx bytes, from the texture archives inside the given packs (nested, maybe compressed)."""
    out = {}

    def walk(b):
        if b[:4] == b"cmp\0":
            b = unpack_cmp(b)
        if b[:4] != b"ARC\0":
            return
        for _t, n, o, s, _h in parse_arc(b):
            d = b[o:o + s]
            if d[:4] == b"btx\0":
                out.setdefault(re.sub(r"\.(btx|tga)$", "", n), d)
            elif d[:4] in (b"ARC\0", b"cmp\0"):
                walk(d)
    for p in paths:
        walk(open(p, "rb").read())
    return out


def _arc(b):
    if b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    return {n: (t, b[o:o + s]) for t, n, o, s, h in parse_arc(b)}


def facial_clips():
    """clip number -> (morph index, eye-node end pose {node: (t, q, s)} in arcade local space) from the character's facial motions."""
    mot = _arc(_arc(open(f"/g/chr/{CC}/{CC}.pac", "rb").read())["motion.pac"][1])
    out = {}
    for n, (_t, b) in mot.items():
        if "_facial_" not in n or b[:4] != b"BMAR":
            continue
        clip = int(n.split("_facial_")[1][:3])
        p = {tag: b[8 + o:8 + o + s] for tag, _x, o, s, _h in parse_arc(b[8:])}["BMA"]
        body = dict(chunks(p))
        if "ANMS" not in body:   # no morph (Saint Snow clip 400 eyehinoise: eye-highlight nodes only): not played
            print("  facial clip", clip, n, "has no morph: skipped")
            continue
        tbl, _cnt = struct.unpack_from("<QH", body["ANMS"], 0)
        _nm, _ch, _h, _x, morph = struct.unpack_from("<QQIHH", p, tbl)
        pose = {}
        if "ANSK" in body:
            for node, tr in E.B.parse_motion(b)["tracks"].items():
                pose[node] = tuple(tr[k][-1][1] if k in tr else None for k in (0, 3, 2))
        out[clip] = (morph, pose)
    return out


def face_data(names, newi, ulocal, end):
    clips = facial_clips()
    idx = {n: i for i, n in enumerate(names)}
    # eye-node poses of the partial blinks (they tuck the eye core / highlight under the lid)
    poses = []
    for clip, (mi, pose) in sorted(clips.items()):
        lst = []
        for node, (t, q, s) in pose.items():
            if node not in idx:
                continue
            bt, bq, bs = ulocal(idx[node])
            tu = M @ np.array(t) if t else bt
            qu = np.array([q[0], -q[2], q[1], q[3]]) if q else bq
            su = np.array(s)[[0, 2, 1]] if s else bs
            lst.append((newi[idx[node]], tu, qu, su))
        if lst:
            poses.append((mi, lst))
    tl = _arc(_arc(open(livepac(SONG), "rb").read())["timeline.pac"][1])
    lip = btl.parse(tl[next(k for k in sorted(tl) if k.startswith(f"score_{SONG}_lyrics_") and k.endswith(".btlb"))][1])
    chara = btl.parse(tl[f"scene_chara_{SONG}_00.btlb"][1])
    # arcade tracks are numbered by character (checked on 0020 against arcade stills): lip sub = char no. + 1 (sub 1 =
    # everyone), expression sub = char no.; char no. = arcade id for muse, id - 10 for Aqours, id - 11 for Saint Snow
    pos = cno(CHAR)
    slot = pos
    # lip sync records: sub 1 (everyone) + sub slot+1; vowel v (1 a .. 7 n) = clip 1000 + v
    subs = {}
    for tr in lip["tracks"]:
        if tr["kind"] == 15:
            subs[tr["sub"]] = [(lip["recs"][ri][0], lip["recs"][ri][1], struct.unpack_from("<i", lip["recs"][ri][3])[0])
                               for fl, ri in tr["pairs"] if fl]
    nlip = sum(len(subs.get(k, [])) for k in (1, slot + 1))
    # ---- the arcade facial module of this character (tools/arcade/batch/arc_facesim.py, ported from ll3.exe): lip records
    # (setLipSync), expression presets (type 10: weight, blend-in / out, speed, 'e' flag; let go 0.18 s before the end),
    # blinks (the generator; type 20 windows hold it, every window counts, one pending end per character) all played on one
    # 60 fps clock; each morph's weight is then cut into linear pieces, written as events: a flat one plus a ramp.
    pb = open("/f/facial_preset_datas.bin", "rb").read()
    p = 0x0C
    while pb[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", pb, p + 4)
        p += 36
        if pb[noff:pb.index(b"\0", noff)].decode() == "s_facial_preset_datas":
            pd = pb[doff:doff + dsz]
    preset = {}
    for r in range(0, len(pd), 72):
        pid, n = struct.unpack_from("<2I", pd, r)
        preset[pid] = [struct.unpack_from("<If", pd, r + 8 + 8 * j) for j in range(n)]
    cv = AS.facial_curves(_arc(open(f"/g/chr/{CC}/{CC}.pac", "rb").read())["motion.pac"][1], _arc, chunks, parse_arc)
    keys = {1000 + c: k for c, (k, ln) in cv.items()}
    fa = AS.Facial(AS.anim_table(open("/f/facial_datas.bin", "rb").read()), {1000 + c for c in cv},
                   {1000 + c: ln for c, (k, ln) in cv.items()}, AS.XorShift128())
    q = []   # (time, order: ends before starts, kind, arg); same-time lip events sub by sub (AS.order_events)
    for sb in (1, slot + 1):
        for s, d, v in subs.get(sb, []):
            q.append((s / FPS + LAG, 1, "lip", (1000 + v, sb)))
            q.append(((s + d) / FPS + LAG, 0, "lip", (-1, sb)))
    win, npre, missing = [], 0, {}
    for tr in chara["tracks"]:
        if tr["sub"] != pos:
            continue
        for fl, ri in tr["pairs"]:
            if not fl:
                continue
            s, d, k, pay, _ = chara["recs"][ri]
            t0 = s / FPS + XLAG
            t1 = max(t0, (s + d) / FPS + XLAG - LEAD)   # lets go 0xb4 ms before the end (12bc30)
            if k == 20:
                win.append((t0, t1))
            elif k == 10:
                pid = struct.unpack_from("<I", pay)[0]
                spd = struct.unpack_from("<f", pay, 8)[0] if len(pay) >= 12 else 1.0
                for c, w in preset.get(pid, []):
                    if c not in cv:
                        missing[c] = missing.get(c, 0) + 1
                q.append((t0, 1, "pre", (preset.get(pid, []), pay[4] == 101, pay[5], spd)))
                q.append((t1, 0, "pend", (preset.get(pid, []), pay[6])))
                npre += 1
    win.sort()
    for i, (t0, t1) in enumerate(win):   # a window starting inside another replaces its pending end
        q.append((t0, 1, "sup", True))
        if not (i + 1 < len(win) and win[i + 1][0] < t1):
            q.append((t1, 0, "sup", False))
    AS.order_events(q)
    k0 = int(np.floor(min([0.0] + [e[0] for e in q]) * FPS)) - 1
    k1 = int(np.ceil(max([end] + [e[0] for e in q]) * FPS)) + 60
    vals = {}
    j = 0
    for kf in range(k0, k1):
        t = kf / FPS
        while j < len(q) and q[j][0] <= t + 1e-9:
            _t, _o, kind, x = q[j]
            j += 1
            if kind == "lip":
                fa.set_lip(x[0])
            elif kind == "pre":
                fa.preset_start(*x)
            elif kind == "pend":
                fa.preset_end(*x)
            else:
                fa.suppress_blink(x)
        fa.update(1.0)
        for an in fa.list:
            c = an.id - 1000
            if an.out <= 0 or c not in clips or keys.get(an.id) is None:
                continue
            m = clips[c][0]
            vals.setdefault(m, np.zeros(k1 - k0))[kf - k0] += an.out * AS.clip_value(keys[an.id], an.time)
    ev = []
    for m in sorted(vals):
        for ta, tb, va, vb in AS.segments(list(np.minimum(vals[m], 1.0)), k0 / FPS, 1 / FPS):
            lo, d = min(va, vb), abs(vb - va)
            if lo > 1e-4:
                ev.append((ta, tb, m, lo, 0.0, 0.0))
            if d > 1e-4:
                ev.append((ta, tb, m, d, tb - ta if vb > va else 0.0, tb - ta if va > vb else 0.0))
    print(f"face: arcade char no. {pos} (lip sub {slot + 1}, expression sub {pos}): {nlip} lip records, {npre} presets, "
          f"{len(fa.blinks)} blinks, {len(win)} no-blink windows, {len(ev)} morph events over {len(vals)} morphs, eye-node poses "
          f"for {len(poses)} clips, preset clips without a {CC} motion: {missing}")
    return poses, sorted(ev)


def mat2quat(R):
    t = np.trace(R)
    if t > 0:
        s = np.sqrt(t + 1) * 2
        q = [(R[2, 1] - R[1, 2]) / s, (R[0, 2] - R[2, 0]) / s, (R[1, 0] - R[0, 1]) / s, s / 4]
    elif R[0, 0] > R[1, 1] and R[0, 0] > R[2, 2]:
        s = np.sqrt(1 + R[0, 0] - R[1, 1] - R[2, 2]) * 2
        q = [s / 4, (R[0, 1] + R[1, 0]) / s, (R[0, 2] + R[2, 0]) / s, (R[2, 1] - R[1, 2]) / s]
    elif R[1, 1] > R[2, 2]:
        s = np.sqrt(1 + R[1, 1] - R[0, 0] - R[2, 2]) * 2
        q = [(R[0, 1] + R[1, 0]) / s, s / 4, (R[1, 2] + R[2, 1]) / s, (R[0, 2] - R[2, 0]) / s]
    else:
        s = np.sqrt(1 + R[2, 2] - R[0, 0] - R[1, 1]) * 2
        q = [(R[0, 2] + R[2, 0]) / s, (R[1, 2] + R[2, 1]) / s, s / 4, (R[1, 0] - R[0, 1]) / s]
    q = np.array(q)
    return q / np.linalg.norm(q)


def q_to_unity(q):  # arcade quaternion (x, y, z, w), vectorised: M v with det(M) = -1 -> (x, -z, y)
    return np.stack([q[..., 0], -q[..., 2], q[..., 1], q[..., 3]], -1)


def wstr(f, s):
    b = s.encode("ascii")
    f.write(struct.pack("<B", len(b)))
    f.write(b)


def main():
    os.makedirs(OUT, exist_ok=True)
    opac = f"/g/chr/{CC}/{OUTFIT}/{OUTFIT}.pac"
    _n, b_mdl = E.find(opac, "mdl")
    model = parse(b_mdl)
    # A model with more than 256 skin bones has several matrix palettes (MTXP chunks: u16 id at +0x10, u16 count at +0x12);
    # bmar_dump.parse appends them in chunk order. Each mesh's u8 joint indices are into ONE palette: u32 at +0x10 of the
    # record its MESH +0x18 pointer names (after nvtx u64, nidx u64). Joint index -> model["palette"] index = base + j.
    # (c15 d101: palette 0 = 239 bones, 1 = 86; legs / btms / topsB / acceA use palette 1.)
    _bml = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}["BML"]
    pal_base, mesh_pal, n_pal = {}, [], 0   # palette id -> first model["palette"] index
    for tag, body in chunks(_bml):
        if tag == "MTXP":
            pid, cnt = struct.unpack_from("<HH", body, 0x10)
            pal_base[pid] = n_pal
            n_pal += cnt
        elif tag == "MESH":
            mesh_pal.append(struct.unpack_from("<I", _bml, struct.unpack_from("<Q", body, 0x18)[0] + 0x10)[0])
    assert len(mesh_pal) == len(model["meshes"]) and n_pal == len(model["palette"]), (len(mesh_pal), n_pal)
    if len(pal_base) > 1:
        print("palettes (id: first index)", pal_base, "of", n_pal)
    an = E.arc_nodes(b_mdl)  # parent names from the +0x08 pointer
    names = [n["name"] for n in model["nodes"]]
    assert names == [a["name"] for a in an]
    idx = {n: i for i, n in enumerate(names)}
    # The +0x08 pointer is each node's own copy of its parent's name (it never points at another node's name string), so the
    # parent is resolved by name, as the nearest EARLIER node with that name (nodes are stored parents first). Dia d132/d432
    # have two nodes each named c14_Dia_bon_hairP{L,R}_DM_03_02 (the second one the child of the first); a whole-list name
    # lookup gave the second one itself as its parent (KeyError in the bind-world loop). Unique names give the same result.
    last, par = {}, []
    for i, a in enumerate(an):
        p = last.get(a["pname"], -1)
        assert p >= 0 or a["pname"] not in idx, ("parent stored after child", a["name"], a["pname"])
        par.append(p)
        last[a["name"]] = i
    axis = idx["bml_axisNode"]
    # skeleton nodes: everything under the axis node that is not a mesh holder (mesh nodes have no parent name)
    keep = [i for i in range(len(names)) if i != axis and par[i] >= 0]
    newi = {o: k for k, o in enumerate(keep)}
    local = [np.array(local_matrix(n), float) for n in model["nodes"]]
    smax = max(abs(np.array(model["nodes"][i]["s"]) - 1).max() for i in keep)
    print(CC, OUTFIT, "song", SONG, "dance", DANCE, "-> id", SID, "| nodes kept", len(keep), "max |bind scale-1|", round(float(smax), 5))

    # bind world (model space, axis node = identity) for checking the palette inverse binds
    world = {}
    for i in keep:  # nodes are stored parents first
        world[i] = local[i] if par[i] == axis else world[par[i]] @ local[i]

    def ulocal(i):
        L = local[i]
        S = np.linalg.norm(L[:3, :3], axis=0)
        R = M @ (L[:3, :3] / S) @ M.T
        return M @ L[:3, 3], mat2quat(R), S[[0, 2, 1]]   # Unity x, y, z = arcade x, z, y axes

    tex_names, tex_idx = [], {}
    btx = {} if TEXDIRS else btx_index([opac, f"/g/chr/{CC}/{CC}.pac"])
    if not TEXDIRS:
        from tex2png import decode

    def tex(name, quiet=False, builtin=False):
        if not name:
            return -1
        name = re.sub(r"\.tga$", "", name)
        if builtin and name not in btx and not any(os.path.exists(f"{d}/{name}.png") for d in TEXDIRS) and \
                name.lower() not in {k.lower() for k in btx}:
            # an *_ef material whose texture is in no pack (c06 Maki d360): ll3 draws it with its built-in white texture
            # ("_builtin_white", 0xffffffff, made by 33af80; the arcade capture 360001 shows her _ef layer opaque white like the
            # members whose 64 x 64 _ef texture is white, notes/arcade_coverage/night_e/NOTES.md)
            print("  texture", name, "is in no pack: _builtin_white")
            name = "_builtin_white"
            if name not in tex_idx:
                from PIL import Image
                Image.new("RGBA", (4, 4), (255, 255, 255, 255)).save(f"{OUT}/{name}.png")
                tex_idx[name] = len(tex_names)
                tex_names.append(name + ".png")
            return tex_idx[name]
        if name in tex_idx:
            return tex_idx[name]
        for d in TEXDIRS:
            p = f"{d}/{name}.png"
            if os.path.exists(p):
                shutil.copy(p, f"{OUT}/{name}.png")
                break
        else:
            if name not in btx:
                # misnamed references in a few packs (OUTFITS_FEASIBILITY.md census): c16 d117 "Yoshiko" for the "yoshiko"
                # texture, c15 d117 "legsB" for "legs". Try the same name ignoring case, then without the part's variant letter.
                low = {k.lower(): k for k in btx}
                alt = low.get(name.lower()) or low.get(re.sub(r"([a-z]+)[A-Z](_(col|sdw)_)", r"\1\2", name).lower())
                if alt:
                    print("  texture alias", name, "->", alt)
                    btx[name] = btx[alt]
            if name not in btx:
                if not quiet:
                    print("  no texture", name)
                return -1
            decode(btx[name]).save(f"{OUT}/{name}.png")
        tex_idx[name] = len(tex_names)
        tex_names.append(name + ".png")
        return tex_idx[name]

    meshes = []
    pal = [(node, np.array(inv)) for node, inv in model["palette"]]
    worst = 0.0
    for node, inv in pal:
        if node in world:
            dev = float(np.abs(world[node] @ inv - np.eye(4)).max())
            if dev > 1e-3:
                print("  inverse bind differs from bind world:", names[node], round(dev, 4), "scale", model["nodes"][node]["s"])
            worst = max(worst, dev)
    print("palette inverse-bind vs bind world, max deviation", round(worst, 6))
    hid = arcshade.hidden_nodes(b_mdl, model, OUTFIT)   # BMD group 8000 hidden by the exe (d127 wings, d132 glasses)
    for node, mesh_i, mat_i in model["draws"]:
        m = model["meshes"][mesh_i]
        mname, tname = model["materials"][mat_i]
        if arcshade.dropped(m["name"], mname):   # unified_mesh (same test for arcshade.json)
            print(f"{m['name']:28} dropped ({mname})")
            continue
        if node in hid:
            print(f"{m['name']:28} dropped (group 8000, hidden by the exe)")
            continue
        # head parts: by material (case-insensitive: "Face_mt" in 41 uses), else by mesh name, because 22 μ's outfits keep the hair on
        # another material (Eli d001: Eli_hair, eye cores; OUTFITS_FEASIBILITY.md census)
        head = mname.lower() in {x.lower() for x in HEAD_MATS} or re.search(r"(^|_)(hair|face|eye)(_|$)", m["name"].lower()) is not None
        part = 1 if m["name"].startswith(DROP) or head else 0   # 1 = arcade head part (hidden with -archdhead sifas)
        d = read_mesh(m)
        tname = re.sub(r"\.tga$", "", tname)
        sdw = tname.replace("_col_", "_sdw_") if "_col_" in tname else re.sub(r"_01$", "_sdw", tname)
        pos = d["pos"] @ M.T
        nrm = d["nrm"] @ M.T
        uv = d["uv"].copy()
        uv[:, 1] = 1 - uv[:, 1]
        tris = d["tris"].copy()
        a, b_, c = pos[tris[:, 0]], pos[tris[:, 1]], pos[tris[:, 2]]
        if (np.cross(b_ - a, c - a) * (nrm[tris[:, 0]] + nrm[tris[:, 1]] + nrm[tris[:, 2]])).sum() < 0:
            tris = tris[:, ::-1]
        ef = re.search(r"_ef$", m["name"], re.I) is not None or re.search(r"_ef(_mt)?$", mname, re.I) is not None   # offscreen-effect mesh
        rec = dict(name=m["name"], col=tex(tname, builtin=ef), sdw=tex(sdw, quiet=True) if sdw != tname else -1, pos=pos, nrm=nrm, uv=uv,
                   tris=tris, part=part, shapes=[], draw=(mesh_i, mat_i))
        if "extra" in d:
            # morph targets (the face): vertex-animation textures in the body model's BMT, 2 texels per vertex (position, normal delta)
            ex = d["extra"]
            for mn in MORPHS:
                T = MOR[mn]
                A = T[(ex[:, 1] * 64).astype(int), (ex[:, 0] * 128).astype(int), :3]
                Bn = T[(ex[:, 3] * 64).astype(int), (ex[:, 2] * 128).astype(int), :3]
                rec["shapes"].append((mn, A @ M.T, Bn @ M.T))
        if "skin" in d:
            j, w = d["skin"]
            j = j + pal_base.get(mesh_pal[mesh_i], 0)   # into this mesh's palette (see pal_base above)
            order = np.argsort(-w, axis=1)[:, :4]
            w4 = np.take_along_axis(w, order, 1)
            j4 = np.take_along_axis(j, order, 1)
            lost = 1 - w4.sum(1)
            w4 = w4 / np.maximum(w4.sum(1, keepdims=True), 1e-9)
            used = sorted(set(j4[w4 > 0].tolist()))
            slot = {p: k for k, p in enumerate(used)}
            j4 = np.vectorize(lambda p: slot.get(p, 0))(j4)
            bones = [newi[pal[p][0]] for p in used]
            M4 = np.eye(4)
            M4[:3, :3] = M
            bp = [M4 @ pal[p][1] @ M4.T for p in used]  # Unity bindpose, mesh space = model root
            rec.update(node=-1, bones=bones, j=j4, w=w4, bp=bp)
            o8 = np.argsort(-w, axis=1, kind="stable")[:, :8]   # the full skin, largest first (ties: the stable order of the 4 above)
            w8 = np.take_along_axis(w, o8, 1).astype(np.float64)
            j8 = np.take_along_axis(j, o8, 1)
            if w8.shape[1] > 4 and (w8[:, 4:] > 0).any():
                ext = sorted(set(j8[w8 > 0].tolist()) - set(used))
                slot8 = dict(slot); slot8.update({p: len(used) + k for k, p in enumerate(ext)})
                s8 = np.vectorize(lambda p: slot8.get(p, 0))(j8)
                s8[w8 <= 0] = 0
                pad = 8 - w8.shape[1]
                if pad > 0:
                    s8 = np.pad(s8, ((0, 0), (0, pad))); w8 = np.pad(w8, ((0, 0), (0, pad)))
                rec["skin8"] = (len(used), [(newi[pal[p][0]], M4 @ pal[p][1] @ M4.T) for p in ext], s8, w8)
            print(f"{m['name']:28} {m['nvtx']:6} vtx skinned, {len(used)} bones, part {part}, weight dropped by 8->4: max {lost.max():.3f} mean {lost.mean():.4f}")
        else:
            rec.update(node=newi[node])
            print(f"{m['name']:28} {m['nvtx']:6} vtx rigid on {names[node]}, part {part}")
        meshes.append(rec)
    faces = [k for k, r in enumerate(meshes) if r["shapes"]]
    assert len(faces) == 1, ("face meshes with morph data", [meshes[k]["name"] for k in faces])

    # ---- dance
    if SONG == "-":   # outfit only (OUTFITS.md): no dance, no face events; the player drives the skeleton from the SIFAS member
        mot = {"frames": 0, "fps": 60.0, "tracks": {}}
    else:
        _dn, dpac = E.find(f"/g/live/{DANCE}/{CC}_{DANCE}.pac", "mot")
        mot = E.B.parse_motion(dpac)
    nfr = int(round(mot["frames"]))
    anim, scl = [], []   # scl: (anim index, frames x 3 Unity local scale) for nodes whose scale keys leave the bind scale
    for i in keep:
        tr = mot["tracks"].get(names[i])
        if not tr:
            continue
        if 2 in tr:
            sv = np.array([k[1] for k in tr[2]])
            if np.abs(sv - np.array(model["nodes"][i]["s"])).max() >= 1e-3:   # squash / stretch keys (Saint Snow fingers): file v3
                scl.append((len(anim), sample_track(tr[2], nfr, False)[:, [0, 2, 1]]))
        q = sample_track(tr[3], nfr, True, slerp=True) if 3 in tr else np.tile(mat2quat(local[i][:3, :3]), (nfr, 1))
        q = q_to_unity(q)
        q *= np.where(q[:, 3:4] < 0, -1, 1)
        p = None
        if 0 in tr and len(tr[0]) > 1:
            tv = np.array([k[1] for k in tr[0]])
            if np.abs(tv - tv[0]).max() > 1e-5:
                p = sample_track(tr[0], nfr, False) @ M.T
        anim.append((newi[i], q, p))
    unbound = sorted(set(mot["tracks"]) - {names[i] for i in keep})
    print("dance tracks", len(mot["tracks"]), "bound", len(anim), "unbound", unbound, "| animated scale", len(scl),
          "range", [round(float(min(s.min() for _, s in scl)), 3), round(float(max(s.max() for _, s in scl)), 3)] if scl else "-")
    # check one bind rotation conversion (matrix path) against the quaternion path
    i0 = idx["Bip001_LeftArm"]
    qa = q_to_unity(mat2quat(local[i0][:3, :3]))
    qb = ulocal(i0)[1]
    assert min(np.abs(qa - qb).max(), np.abs(qa + qb).max()) < 1e-5, (qa, qb)

    fname = f"{OUT}/c{SID:02d}_{OUTFIT}.arch"
    with open(fname, "wb") as f:
        f.write(b"ARCH")
        f.write(struct.pack("<i", 3 if scl else 2))
        f.write(struct.pack("<i", len(keep)))
        for i in keep:
            t, q, s = ulocal(i)
            wstr(f, names[i])
            f.write(struct.pack("<i", newi[par[i]] if par[i] != axis else -1))
            f.write(struct.pack("<3f4f3f", *t, *q, *s))
        f.write(struct.pack("<i", len(tex_names)))
        for t in tex_names:
            wstr(f, t)
        f.write(struct.pack("<i", len(meshes)))
        for r in meshes:
            wstr(f, r["name"])
            f.write(struct.pack("<6i", r["col"], r["sdw"], r["node"], len(r["pos"]), r["tris"].size, r["part"]))
            for k in ("pos", "nrm", "uv"):
                f.write(r[k].astype("<f4").tobytes())
            f.write(r["tris"].astype("<i4").tobytes())
            f.write(struct.pack("<i", len(r["shapes"])))
            for sn, dp, dn in r["shapes"]:
                wstr(f, sn)
                f.write(dp.astype("<f4").tobytes())
                f.write(dn.astype("<f4").tobytes())
            if r["node"] < 0:
                f.write(struct.pack("<i", len(r["bones"])))
                f.write(np.array(r["bones"], "<i4").tobytes())
                f.write(np.array(r["bp"], "<f4").tobytes())  # nBones x 4x4, row-major
                f.write(r["j"].astype("<i4").tobytes())
                f.write(r["w"].astype("<f4").tobytes())
        f.write(struct.pack("<ifi", nfr, float(mot["fps"]), len(anim)))
        for n, q, p in anim:
            f.write(struct.pack("<iB", n, p is not None))
        if anim:
            Q = np.stack([q for _, q, _ in anim], 1)
            f.write(np.round(np.clip(Q, -1, 1) * 32767).astype("<i2").tobytes())
        P = [p for _, _, p in anim if p is not None]
        if P:
            f.write(np.stack(P, 1).astype("<f4").tobytes())
        if scl:   # v3: i32 nScl, nScl * i32 anim index, frames*nScl*3 f32 local scale
            f.write(struct.pack("<i", len(scl)))
            f.write(np.array([a for a, _ in scl], "<i4").tobytes())
            f.write(np.stack([s for _, s in scl], 1).astype("<f4").tobytes())
        # ---- face (v2)
        fm = faces[0]
        poses, events = face_data(names, newi, ulocal, nfr / float(mot["fps"]) + LAG) if SONG != "-" else ([], [])
        f.write(struct.pack("<i", fm))
        f.write(struct.pack("<i", len(poses)))
        for mi, lst in poses:
            f.write(struct.pack("<ii", mi, len(lst)))
            for n, t, q, s in lst:
                f.write(struct.pack("<i3f4f3f", n, *t, *q, *s))
        f.write(struct.pack("<i", len(events)))
        for e in events:
            f.write(struct.pack("<ffifff", *e))
        f.write(struct.pack("<ii", newi[idx["Bip001_eye_L_ctrl"]], newi[idx["Bip001_eye_R_ctrl"]]))
    s8 = [(k, r) for k, r in enumerate(meshes) if r.get("skin8")]
    if s8:
        with open(fname[:-5] + ".skin8.bin", "wb") as f:
            f.write(b"SKW8" + struct.pack("<ii", 1, len(s8)))
            for k, r in s8:
                nb, ext, sl, wt = r["skin8"]
                f.write(struct.pack("<iiii", k, len(r["pos"]), nb, len(ext)))
                for nd, bp8 in ext:
                    f.write(struct.pack("<i", nd)); f.write(np.asarray(bp8, "<f4").tobytes())
                f.write(sl.astype("<i4").tobytes()); f.write(wt.astype("<f4").tobytes())
        print("wrote", fname[:-5] + ".skin8.bin", "|", len(s8), "meshes with weight past the 4th influence")
    print("wrote", fname, "| meshes", len(meshes), "textures", len(tex_names), "morphs", len(MORPHS), "| anim nodes", len(anim),
          "with position", len(P), "frames", nfr, "fps", mot["fps"])
    # arcade shading data for ArcMember (arcshade.json / .bin, the pass textures), read only with the arcShading switch
    arcshade.write(OUT, CC, opac, model, b_mdl, [r["draw"] for r in meshes], use_shared=False)

    def world_at(fr):   # arcade world positions (Unity space, arcade units) at a dance frame; scale tracks left out (fingers only)
        Wq, Wp = {}, {}
        A = {n: (q[fr], p[fr] if p is not None else None) for n, q, p in anim}
        out = {}
        for i in keep:
            t, q, _s = ulocal(i)
            k = newi[i]
            if k in A:
                q = A[k][0]
                if A[k][1] is not None:
                    t = A[k][1]
            R = quat_m(q)
            if par[i] == axis:
                Wq[i], Wp[i] = R, t
            else:
                Wq[i] = Wq[par[i]] @ R
                Wp[i] = Wp[par[i]] + Wq[par[i]] @ t
            out[names[i]] = Wp[i]
        return out

    # ---- the girl's height in the arcade's own dance: head above the lower foot, every 30th frame (arcade units = m)
    if not nfr:
        return
    hs = []
    for fr in range(0, nfr, 30):
        w = world_at(fr)
        hs.append(w["Bip001_Head"][1] - min(w["Bip001_LeftFoot"][1], w["Bip001_RightFoot"][1]))
    print("height: dance head above feet median %.4f (%d frames, every 30th)" % (float(np.median(hs)), len(hs)))

    ARCD = os.environ.get("HD_ARCD", "/dc/out/c01.arcd")   # the batch c01.arcd of 0020, for the hips cross-check
    if not (ARC == 1 and DANCE == "0020" and os.path.exists(ARCD)):
        return
    # ---- cross-check: hips world position (Unity space) vs dance_camera/out/c01.arcd
    with open(ARCD, "rb") as f:
        b = f.read()
    nf = struct.unpack_from("<i", b, 8)[0]
    o = 4 + 4 + 4 + 4 * 4
    nb = struct.unpack_from("<i", b, o)[0]
    o += 4
    for _ in range(nb):
        for _k in range(4):
            o += 1 + b[o]
        o += 12
    hp = np.frombuffer(b, "<f4", nf * 3, o).reshape(nf, 3)
    for fr in (0, 2000, 5000, 8000):
        w = world_at(fr)
        print("hips frame", fr, "arch", np.round(w["Bip001_Hips"], 4), "arcd", np.round(hp[fr], 4),
              "head", np.round(w["Bip001_Head"], 3))


def quat_m(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


if __name__ == "__main__":
    main()
