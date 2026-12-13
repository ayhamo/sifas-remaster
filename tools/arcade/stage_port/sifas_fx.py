"""SIFAS stage effects for a ported arcade stage: gimmick table + material animations in the stage pac, gimmick events in
the song timeline. Everything stage-specific lives in a config module under stage_port/stages/ (see
stages/st091_snow_halation.py); this file is the generic builder.

How the arcade fires stage effects (ll3.exe, see ANALYSIS.md):
  * live/NNNN/NNNN.pac -> timeline.pac -> scene_stage_NNNN_00.btlb holds timed records; tracks (3,1) / (3,2) carry
    gimmick events, record type 0xC9..0xD4 (0xCB = effect -> group 8; 0xCD / 0xCE = effect -> group 10 / 33;
    0xCC = effect -> group 44 + payload byte 4 (1..11); 0xCA = motion -> group 60 + payload byte 0; ...).
    Frames at 60 fps on the song's audio clock.
  * stage/stNNN.pac -> data.pac -> gimmick_data.gmk (BLBN, s_gimmick_datas, 112-byte rows). The event reaches every
    row whose +0x0C equals the group (stock rows all have -1 there, so stock stages never react to these events).
    type 4 = particle effect from common ef.pac, +0x58 = effect number (ef_0NN_*.efxa); the record payload's first
    u32, when > 0, replaces it. type 1 = play animation +0x28 (motion.pac <name>.bmarc), used here for material
    colour animations (bma_anim.py).
  * the donor for data.pac / row templates / motion.pac wrapper is st006 (rows: kamihubuki = type 4, lightbox01 =
    type 1; motion.pac holds lightbox01.bmarc, which is renamed and rewritten).

Config module fields:
  SONG = "0020"; OFFSET (arcade time = SIFAS time + OFFSET); END (SIFAS timeline end, s)
  ROWS = [dict(grp=, name=, ef=) | dict(grp=, name=, anim=)]
  EVENTS = [(record type, SIFAS start s, SIFAS end s, payload (u32, u32))]
  ANIMS = {anim name: [(material, {pid: [(SIFAS time s, value tuple)]})]}   (keys are shifted by OFFSET)
  VIS = [(model node name, [(SIFAS time s, (0.0 hidden / 1.0 shown,))])]   (ANVS visibility tracks in the same bmarc)
  NODES = [(model node name, {pid: [(SIFAS time s, value tuple)]})]   (ANSK node tracks: 0 translation, 3 quaternion
          xyzw, 2 scale; in arcade model space. Slot nodes of prop slots sit at identity, so the keys are the world
          delta that moves the baked geometry)
  LIGHTS_SET = {light_data.lgt entry: {"col": hex, "dim": hex, "f30": float}}   (see set_lights)
  RECORDS = [(track kind, sub, record type, arcade start frame, length frames, payload bytes)]   (scene_stage, raw;
            e.g. type 60 on (7,1) = stage light scale fade, payload struct.pack("<hH", 1..100, 0))

  ANIM_T0 (SIFAS s when 0xCA starts the material animation) / ANIM_RATE (bmarc frames per song s, default 120)
  CAMERA_RECORDS = like RECORDS, for the camera btlb scene_NNNN_000_default.btlb (flare bands: types 100 / 101)
  FLARE_STAGE, FLARE_COLOURS = {flare id: "RRGGBBAA"} -> live_common.pac stage row (needs the two extra arguments)

usage: python sifas_fx.py CONFIG.py ST_IN ST006_PAC LIVE_IN ST_OUT LIVE_OUT [LIVE_COMMON_IN LIVE_COMMON_OUT]
"""
import importlib.util, os, struct, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "costume_port"))
from add_cards import unpack_cmp, pack_cmp, blbn_syms
from sifas_stage import recs, find_align
from ps4cos import arc_rebuild
import bma_anim, btl

ROW = 112
FPS = 60
TEMPLATE_ROW = {4: 10, 1: 1}     # st006 row index by type: 10 kamihubuki (effect), 1 lightbox01 (animation)
DONOR_ANIM = "lightbox01"


def entry(arc, name):
    for i, (n, p, z) in enumerate(recs(arc)):
        if n == name:
            return i, arc[p:p + z]
    raise SystemExit("missing " + name)


def load_config(path):
    spec = importlib.util.spec_from_file_location("stage_cfg", path)
    cfg = importlib.util.module_from_spec(spec); spec.loader.exec_module(cfg)
    for k, v in (("ROWS", []), ("EVENTS", []), ("ANIMS", {}), ("LIGHTS_SET", {}), ("RECORDS", []),
                 ("ANIM_T0", None), ("ANIM_RATE", 2 * FPS), ("CAMERA_RECORDS", []), ("FLARE_COLOURS", {}),
                 ("LGT_SYMS", {}), ("VIS", []), ("NODES", [])):
        if not hasattr(cfg, k):
            setattr(cfg, k, v)
    return cfg


def gmk_with_rows(m, rows):
    """Return gimmick_data.gmk whose s_gimmick_datas is a new table of `rows` = [(template row bytes, dict)], placed
    in a new DATA chunk before POF0. Old rows stay in the file unused."""
    m = bytearray(m)
    sp, _, _ = blbn_syms(m)["s_gimmick_datas"]
    pof = m.rfind(b"POF0")
    psz = struct.unpack_from("<I", m, pof + 4)[0]
    count = struct.unpack_from("<I", m, pof + 12)[0]
    entries = list(struct.unpack_from("<%dI" % (psz // 4 - 1), m, pof + 16))
    tail = m[pof + 12 + psz:]
    # chunk body starts at the next multiple of 8 after the 12-byte header (gap not counted in the size), as in
    # add_stage.py; 16-alignment padding inside the body is counted
    base = (pof + 12 + 7) // 8 * 8; gap = base - (pof + 12)
    arr = base + (-base) % 16
    strings = bytearray(); at = {}
    sbase = arr + ROW * len(rows)

    def s(text):
        if text not in at:
            at[text] = sbase + len(strings)
            strings.extend(text.encode() + b"\0"); strings.extend(b"\0" * ((-len(strings)) % 8))
        return at[text]
    body = bytearray(b"\0" * (arr - base)); new_ptrs = []
    for k, (tmpl, row) in enumerate(rows):
        r = bytearray(tmpl); o = arr + ROW * k
        grp = row["grp"]
        struct.pack_into("<iiii", r, 0, grp, 0, -1, grp)    # id, shown from stage level 0, no cap, event group (+0x0C)
        struct.pack_into("<Q", r, 0x18, s(row["name"])); new_ptrs.append(o + 0x18)
        if "anim" in row:
            struct.pack_into("<Q", r, 0x28, s(row["anim"])); new_ptrs.append(o + 0x28)
            # +0x31 tint mode: the gimmick object re-tints every animated material each frame with a per-member
            # colour (s_imageColorEmission): 0 emission x colour, 1 modifier = colour, 2 both (lightbox01's value),
            # 3 none. Stage animations want their own colours, so 3 (green was lost under the template's 2).
            r[0x31] = row.get("tint_mode", 3)
        else:
            struct.pack_into("<Q", r, 0x28, 0)
        struct.pack_into("<Q", r, 0x38, 0)                  # no attach node (stage origin)
        struct.pack_into("<i", r, 0x58, row.get("ef", 0))
        body += r
    body += strings; body += b"\0" * ((-len(body)) % 8)
    chunk = b"DATA" + struct.pack("<II", len(body), 0x80000) + bytes(gap) + body
    allp = entries + new_ptrs
    pof_new = struct.pack("<I", count + len(new_ptrs)) + struct.pack("<%dI" % len(allp), *allp)
    out = bytearray(m[:pof] + chunk + b"POF0" + struct.pack("<II", len(pof_new), 0x40000) + pof_new + tail)
    struct.pack_into("<Q", out, sp + 12, arr)
    struct.pack_into("<I", out, sp + 32, ROW * len(rows))
    return bytes(out)


def frames(t, cfg):
    return round((t + cfg.OFFSET) * FPS)


def motion_pac(mo6, cfg):
    """st006 motion.pac with lightbox01.bmarc replaced by one bmarc per config animation (names must be 10 chars, the
    donor's length, so the ARC records can be renamed in place). Returns None when the config has no animations."""
    if not cfg.ANIMS:
        return None
    assert len(cfg.ANIMS) == 1, "one material animation per stage for now"
    (name, mats), = cfg.ANIMS.items()
    assert len(name) == len(DONOR_ANIM), name
    i, bm = entry(mo6, DONOR_ANIM + ".bmarc")
    inner = bm[8:]
    j, part = entry(inner, DONOR_ANIM)
    # The gimmick clock runs from the 0xCA event at ANIM_RATE bmarc frames per song second (the engine advances it
    # twice per update: 2 x 60) and never resyncs, so keys go to (t - ANIM_T0) * ANIM_RATE.
    t0 = cfg.ANIM_T0 if cfg.ANIM_T0 is not None else -cfg.OFFSET
    rate = cfg.ANIM_RATE
    length = round((cfg.END - t0) * rate) + rate

    def conv_keys(keys):
        out = [(round((t - t0) * rate), v) for t, v in keys if t > t0]
        before = [v for t, v in keys if t <= t0]
        if before:                                   # value at the event = last key at or before it (step tracks)
            out.insert(0, (0, before[-1]))
        return out
    conv = [(mat, {pid: conv_keys(keys) if keys is not None else None for pid, keys in tracks.items()})
            for mat, tracks in mats]
    vis = [(node, conv_keys(keys)) for node, keys in cfg.VIS]
    nodes = [(node, {pid: conv_keys(keys) for pid, keys in tracks.items()}) for node, tracks in cfg.NODES]
    new_inner = arc_rebuild(inner, {j: bma_anim.material_part(part, length, conv, vis, nodes)}, find_align(inner))
    new_bm = bm[:8] + bma_anim.rename_arc(new_inner, DONOR_ANIM, name)
    out = arc_rebuild(mo6, {i: new_bm}, find_align(mo6))
    return bma_anim.rename_arc(out, DONOR_ANIM, name)


def set_lgt_syms(lgt, syms):
    """Overwrite whole light_data.lgt blocks by symbol: {"diffusionData": bytes, ...}. Stock layouts (all stages):
    diffusionData 16 bytes = f32 threshold? (3.0; st101 2.0, st112 0.0), f32 strength (0.3; st101 0.4), f32 3.0,
    RGBA8 colour (ffffffff); colorCorrectionData 5 x f32 (1.0 = off); fogData RGBA8 x 2, f32 near, far, strength."""
    if not syms:
        return lgt
    cmp = lgt[:8] == b"cmp\0lzma"
    m = bytearray(unpack_cmp(lgt) if cmp else lgt)
    table = blbn_syms(m)
    for k, v in syms.items():
        _, off, size = table[k]
        assert len(v) == size, (k, len(v), size)
        m[off:off + size] = v
    return pack_cmp(bytes(m)) if cmp else bytes(m)


def set_lights(lgt, changes):
    """light_data.lgt s_light_datas entries (52 bytes): +0 group (1 stage, 2 characters), +4 type (0 dir, 1 ambient,
    2 point, 3 spot), +8 colour RGBA8, +0x2C dim colour RGBA8 (at light scale 0, see timeline type 60), +0x30 f32
    ambient character floor. changes = {entry index: {"col": hex, "dim": hex, "f30": float}}."""
    if not changes:
        return lgt
    cmp = lgt[:8] == b"cmp\0lzma"
    m = bytearray(unpack_cmp(lgt) if cmp else lgt)
    _, off, size = blbn_syms(m)["s_light_datas"]
    for k, ch in changes.items():
        assert k < size // 52, k
        e = off + 52 * k
        if "col" in ch:
            m[e + 8:e + 12] = bytes.fromhex(ch["col"])
        if "dim" in ch:
            m[e + 0x2C:e + 0x30] = bytes.fromhex(ch["dim"])
        if "f30" in ch:
            struct.pack_into("<f", m, e + 0x30, ch["f30"])
    return pack_cmp(bytes(m)) if cmp else bytes(m)


def build_stage(cfg, st_in, st006):
    top = unpack_cmp(st_in) if st_in[:8] == b"cmp\0lzma" else st_in
    i_data, data_old = entry(top, "data.pac")
    _, light = entry(data_old, "light_data.lgt")
    light = set_lgt_syms(set_lights(light, cfg.LIGHTS_SET), cfg.LGT_SYMS)
    s6 = unpack_cmp(st006) if st006[:8] == b"cmp\0lzma" else st006
    _, data6 = entry(s6, "data.pac")
    i_g, gmk6 = entry(data6, "gimmick_data.gmk")
    i_l, _ = entry(data6, "light_data.lgt")
    _, off, _ = blbn_syms(gmk6)["s_gimmick_datas"]
    tmpl = {t: gmk6[off + ROW * k: off + ROW * (k + 1)] for t, k in TEMPLATE_ROW.items()}
    for t, r in tmpl.items():
        assert struct.unpack_from("<i", r, 0x20)[0] == t
    rows = [(tmpl[1 if "anim" in r else 4], r) for r in cfg.ROWS]
    gmk = gmk_with_rows(gmk6, rows)
    rep = {i_data: arc_rebuild(data6, {i_g: gmk, i_l: light}, find_align(data6))}
    _, mo6 = entry(s6, "motion.pac")
    mo = motion_pac(mo6, cfg)
    if mo is not None:
        i_m, _ = entry(top, "motion.pac")
        rep[i_m] = mo
    out = arc_rebuild(top, rep, find_align(top))
    return pack_cmp(out) if st_in[:8] == b"cmp\0lzma" else out


def build_live(cfg, live):
    cmp = live[:8] == b"cmp\0lzma"
    top = unpack_cmp(live) if cmp else live
    i_tl, tl = entry(top, "timeline.pac")
    i_st, stb = entry(tl, "scene_stage_%s_00.btlb" % cfg.SONG)
    t = btl.parse(stb)
    for typ, start, end, (a, b) in cfg.EVENTS:
        f0 = max(0, frames(start, cfg)); f1 = frames(end, cfg)
        for sub in (1, 2):                 # both modes of the stage-gimmick track
            btl.add_clip(t, 3, sub, f0, f1 - f0, typ, struct.pack("<II", a, b))
    for kind, sub, typ, start, length, payload in cfg.RECORDS:     # other tracks, raw: frames and payload bytes
        btl.add_clip(t, kind, sub, start, length, typ, payload)
    rep = {i_st: btl.build(t)}
    if cfg.CAMERA_RECORDS:                                         # camera timeline (flare bands, track (0,1))
        i_cam, cb = entry(tl, "scene_%s_000_default.btlb" % cfg.SONG)
        c = btl.parse(cb)
        for kind, sub, typ, start, length, payload in cfg.CAMERA_RECORDS:
            btl.add_clip(c, kind, sub, start, length, typ, payload)
        rep[i_cam] = btl.build(c)
    new_tl = arc_rebuild(tl, rep, find_align(tl))
    out = arc_rebuild(top, {i_tl: new_tl}, find_align(top))
    return pack_cmp(out) if cmp else out


def build_live_common(cfg, lc):
    """live_common.pac with this stage's flare-band colour row (flare_row.py) = {flare id: RRGGBBAA}."""
    import flare_row
    from add_cards import find
    i, m = find(lc, "camera_env_datas.bin")
    spec = ",".join("%d:%s" % (k, v) for k, v in sorted(cfg.FLARE_COLOURS.items()))
    return flare_row.arc_rebuild(lc, {i: flare_row.add_row(m, cfg.FLARE_STAGE, spec)})   # add_cards' ARC writer


def main():
    cfg_path, st_in, st006, live_in, st_out, live_out = sys.argv[1:7]
    cfg = load_config(cfg_path)
    open(st_out, "wb").write(build_stage(cfg, open(st_in, "rb").read(), open(st006, "rb").read()))
    open(live_out, "wb").write(build_live(cfg, open(live_in, "rb").read()))
    print("wrote", st_out, os.path.getsize(st_out), live_out, os.path.getsize(live_out))
    if len(sys.argv) > 8 and cfg.FLARE_COLOURS:                   # optional: LIVE_COMMON_IN LIVE_COMMON_OUT
        lc_out = sys.argv[8]
        open(lc_out, "wb").write(build_live_common(cfg, open(sys.argv[7], "rb").read()))
        print("wrote", lc_out, os.path.getsize(lc_out), "(%d flare ids)" % len(cfg.FLARE_COLOURS))


if __name__ == "__main__":
    main()
