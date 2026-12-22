"""Parser for the SIFAC arcade (ll3.exe) effect archives `ef_NNN_*.efxa` ("FirehawkArchiveDatas", bl::efx).

Layout and field names come from the loader in ll3.exe (RVAs, image base 0x140000000); the format write-up is
notes/arcade_coverage/efx_fmt/FORMAT.md. Every structure size is checked: all 222 stock efxa files parse to exactly
their efx entry size.

Offsets: `off` = file offset inside the record. The runtime keeps an emitter record at node+0x10, so the in-memory
"ED" offsets used by ll3.exe code (and by notes/arcade_coverage/efx_rt) are file offset + 0x10.

usage:
  efxa.py dump <out_dir> <id> [<id> ...]      effects by id from ef.pac (stock common.pac.arcade), JSON + PNG
  efxa.py dump <out_dir> <file.efxa> [...]    the same for loose files
  efxa.py check                                parse every effect in ef.pac and verify the sizes
  efxa.py ids                                  id -> file name table of ef.pac
Python: python -I -X utf8 tools/arcade/efx/efxa.py ...
"""
import json
import lzma
import os
import struct
import sys
import zlib

GAME = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")
COMMON = GAME + "/common/common.pac.arcade"   # stock; the modded common.pac has the same 222 efxa (byte-identical)

# --------------------------------------------------------------------------------------------------------------------
# containers


def unpack_cmp(b):
    """cmp\\0 wrapper: "cmp\\0", method ("zlib"/"lzma"), u32 packed, u32 unpacked, stream. The lzma stream is
    LZMA-alone without its size field; decoded with an unknown size because the modded common.pac has an end marker."""
    packed, unpacked = struct.unpack_from("<II", b, 8)
    if b[4:8] == b"zlib":
        out = zlib.decompress(b[16:16 + packed])
    else:
        s = b[16:16 + packed]
        out = lzma.LZMADecompressor(lzma.FORMAT_ALONE).decompress(s[:5] + b"\xff" * 8 + s[5:], max_length=unpacked)
    assert len(out) == unpacked, "cmp: %d bytes decoded, header says %d" % (len(out), unpacked)
    return out


def arc(b):
    """ARC archive as ll3.exe 2de720 walks it (Traverser_type_id 749920 / Traverser_type_filename 749930 compare the
    record tag + u16 id at rec+4, or tag + filename hash at rec+8).
    0x00 "ARC\\0", 0x04 bytes 00 01 (u16 LE 0x0100), 0x06 u16 record count, 0x08 u16 offset count, 0x10 char[32] archive name,
    0x30 u32 offsets[offset count]; records at (noff*4 + 0x4f) & ~0x1f, each: tag[4], u16 id, u16 offset index,
    u32 name hash, u16 ?, u8 name length (incl. NUL) at +0xe, name at +0x14, stride (namelen + 0x33) & ~0x1f.
    Entry at offsets[index]: u32 size, u16 alignment, u8 flags (1 = cmp-wrapped), payload at
    entry + ((align - 1 + 8) & ~(align - 1)). Several records may share one entry (the 3 'mdl wing' of ef_023)."""
    assert b[:4] == b"ARC\0" and b[4:6] == b"\0\1", b[:8]
    n, noff = struct.unpack_from("<HH", b, 6)
    offs = struct.unpack_from("<%dI" % noff, b, 0x30)
    pos = (noff * 4 + 0x4f) & ~0x1f
    out = []
    for _ in range(n):
        tag = b[pos:pos + 4].rstrip(b"\0").decode("latin1")
        rid, idx, h = struct.unpack_from("<HHI", b, pos + 4)
        nl = b[pos + 0xe]
        name = b[pos + 0x14:pos + 0x14 + nl].split(b"\0")[0].decode("latin1")
        o = offs[idx]
        size, al, fl = struct.unpack_from("<IHB", b, o)
        data = b[o + ((al - 1 + 8) & ~(al - 1)):][:size]
        if fl & 1 and data[:4] == b"cmp\0":
            data = unpack_cmp(data)
        out.append(dict(tag=tag, id=rid, index=idx, hash=h, name=name, data=data))
        pos += (nl + 0x33) & ~0x1f
    return dict(name=b[0x10:0x30].split(b"\0")[0].decode("latin1"), entries=out)


def name_hash(s):
    """filename hash stored at record+8 and matched by Traverser_type_filename (381790): h = h*33 + c; h + (h >> 5)."""
    h = 0
    for c in s.encode("latin1"):
        h = (h * 33 + c) & 0xffffffff
    return (h + (h >> 5)) & 0xffffffff


_PACS = {}


def ef_pac(common=COMMON):
    """ef.pac (all efxa, record id = effect id) and ef_common.pac (shared textures) from common.pac."""
    if common not in _PACS:
        b = open(common, "rb").read()
        if b[:4] == b"cmp\0":
            b = unpack_cmp(b)
        top = {e["name"]: e["data"] for e in arc(b)["entries"]}
        _PACS[common] = (arc(top["ef.pac"]), arc(top["ef_common.pac"]))
    return _PACS[common]


def efxa_by_id(eid, common=COMMON):
    """106a60 / 13c190 / 263100 / 256b40 / 11f300: FUN_1402de4c0(ef.pac, 'efx' 0x786665, id & 0xffff)."""
    for e in ef_pac(common)[0]["entries"]:
        if e["tag"] == "efx" and e["id"] == (eid & 0xffff):
            return e["name"], e["data"]
    return None, None


# --------------------------------------------------------------------------------------------------------------------
# field tables: (file offset, type, name, source). Types: u8 u16 u32 i32 f32 str<N> rv (0x18-byte random value)
# rv = {base f32, amount f32, seed u32, flags u32 (1 amount is % of base, 2 clamp min, 4 clamp max), min f32, max f32}
# (371c40 / 371cc0; the seed field is used by the per-parameter RNG, efx_rt 3735c0).

HEADER = [  # effect header, 0x180 bytes; copied by 351a70 into the effect data object (RD); defaults 352320
    (0x00, "u32", "magic_01020609", "351c60 compares the 4 bytes with DAT_14085309c"),
    (0x04, "u32", "u04", "352320 default 0"),
    (0x08, "u32", "efx_size", "352320 default 0; equals the efx entry size in all 222 files"),
    (0x0c, "i32", "fps", "352320 default 0x3c; root+0x1a0 = 60/fps scales every frame count (efx_rt 353240)"),
    (0x10, "str128", "name", "351a70 bytewise copy 0x80"),
    (0xa8, "f32x3", "scale_a8", "352320 default 1,1,1 (meaning not traced)"),
    (0xb4, "u8x4", "bytes_b4", "351a70 copies 4 single bytes"),
    (0xb8, "f32x4", "color_b8", "352320 default DAT_140b632b8 (1,1,1,1)"),
    (0xf0, "u32", "seed", "efx_rt: root RNG seed RD+0xf0"),
    (0xfc, "u32", "emitter_count", "351c60 loops 351df0+371a00"),
    (0x100, "u32", "texture_count", "351c60 loops 351f50+371ed0 (0x230 each)"),
]

RV_NAMES = ["base", "amount", "seed", "flags", "min", "max"]

EMITTER = [  # emitter record, 0x1530 bytes + curves + (type 5) model-anim block + children; 370130 copy, 36f270 defaults
    (0x000, "str128", "name", "370130 bytewise copy 0x80 (editor name, cp932)"),
    (0x080, "u8", "draw_enabled", "374980 draws only if ED+0x90 != 0; 378940 child emitters only if != 0 (default 1)"),
    (0x081, "u8x3", "bytes_81", "370130 single bytes"),
    (0x084, "u32", "flags", "ED+0x94: bit8 shader _fe (384d60), bit29 shader _sp (384c30), bits15/16/17 random sign "
                           "of rotation velocity x/y/z (377960); bits4/5 recomputed at load (371b00)"),
    (0x088, "u32", "seed", "ED+0x98 emitter RNG seed (efx_rt)"),
    (0x09c, "rv", "emitter_life", "ED+0xac frames, <=0 infinite (efx_rt 3740b0)"),
    (0x0b4, "rv", "emit_delay", "ED+0xc4 frames (efx_rt 3740b0)"),
    (0x0cc, "rv", "emit_interval", "ED+0xdc frames (efx_rt 3740b0)"),
    (0x0e4, "rv", "emit_rate", "ED+0xf4 particles per interval (efx_rt 3740b0)"),
    (0x128, "rv", "rv_128", "ED+0x138, per-parameter seed slot (efx_rt); meaning not traced"),
    (0x144, "rv", "rv_144", "ED+0x154, per-parameter seed slot (efx_rt); meaning not traced"),
    (0x150, "u32", "shape", "ED+0x160 emitter shape: 1 circle/arc, 2 sphere/cone, 3 box, 4 cylinder, 5 rectangle, "
                            "6 model mesh (efx_rt 3880d0); 6 also loads a model by name (352150 / 3520c0)"),
    (0x154, "u32", "shape_axis", "efx_rt 3880d0 [1] axis 0/1/2"),
    (0x158, "f32", "shape_radius", "efx_rt 3880d0 [2]"),
    (0x15c, "f32x3", "shape_size", "efx_rt 3880d0 [3..5] box size"),
    (0x168, "f32x2", "shape_angle_range", "efx_rt 3880d0 [6..7] degrees (default 0, 360)"),
    (0x170, "f32x2", "shape_cone_angles", "efx_rt 3880d0 [8..9] degrees (default 0, 180)"),
    (0x178, "f32", "shape_inner_percent", "efx_rt 3880d0 [10] hollow %"),
    (0x298, "str128", "shape_model_name", "352150: shape 6 -> 381790 'mdl' lookup by filename hash of ED+0x2a8"),
    (0x348, "blk0x114", "transform", "370fa0 copy; efx_rt: transform random values (ED+0x358 + 8, 0x20, 0x38 ...)"),
    (0x45c, "rv", "particle_width", "377960: ED+0x46c -> particle+0x4a8 (curve 0x101 width)"),
    (0x474, "rv", "particle_height", "377960: ED+0x484 -> particle+0x4c0 (curve 0x102 height)"),
    (0x48c, "rv", "particle_depth", "377960: ED+0x49c -> particle+0x4d8 (curve 0x103 depth)"),
    (0x4a4, "rv", "particle_scale", "377960: ED+0x4b4 -> particle+0x490 (curve 0x100 scale)"),
    (0x4bc, "rv", "particle_life", "376660: RV(ED+0x4cc) * root fps factor = particle life in frames (<=0 dead)"),
    (0x4d4, "u32", "u4d4", "3778e0: if (v & ~3) == 0 and v != 1 (and +0x11fc != 2) the particle takes the emitter "
                         "instance vector +0x214; 383200 / 383d30: 0 = spin / homing centre is the emitter world "
                         "position, != 0 = origin (space mode; full meaning not traced)"),
    (0x4d8, "u32", "renderer", "ED+0x4e8, 374980: 0 Null, 1 Ring (3901f0), 2/3/4 Particle (38c440), 5 Model "
                               "(38ef10, model at +0x123c), 6 Trail (3895b0); 371b00 / 384c30 also test it"),
    (0x4dc, "u32", "u4dc", "36f270 default 2"),
    (0x4e0, "u32x2", "u4e0", "36f270 default 2, 0"),
    (0x4ec, "u32", "u4ec", "ED+0x4fc, 371b00 (!= 1), 38dac0 (== 1 with renderer != 2); 36f270 default 3"),
    (0x500, "f32", "f500", "36f270 default 90"),
    (0x504, "f32", "f504", "36f270 default 135"),
    (0x508, "f32", "min_speed_kill", "376aa0: > 0 kills the particle when |velocity +0x5c| <= v * p+0x88"),
    (0x520, "f32x3", "color0", "36fbb0 colour block (0x94): rgb, 375db0 base colour (curve 0x301 colour blends to "
                               "color1 when color_mode == 1)"),
    (0x52c, "f32x3", "color1", "375db0 second colour"),
    (0x538, "rv", "alpha", "375db0 curve 0x300 alpha evaluated through this RV"),
    (0x550, "f32x3", "color2_550", "375c40 copies to the colour state (+0x64..+0x6c), multiplied by the root colour "
                                   "when root flag 0x10"),
    (0x55c, "rv", "rv_55c", "375c40: RV(C+0x3c) -> colour state +0x70 (curve 0x305 colorscale target +0x78)"),
    (0x574, "u32", "color_mode", "375db0 C+0x54: 1 = lerp color0->color1 by curve 'color', 3 = per-channel curves"),
    (0x578, "u32", "color_flags", "375c40 C+0x58: 0x2000 multiply rgb by the instance colour, 0x4000 alpha"),
    (0x57c, "u32", "u57c", "375c40 C+0x5c != 0 copies the colour state"),
    (0x59c, "rv", "rv_59c", "375c40: RV(C+0x7c) -> colour state +0x60"),
    (0x5b4, "u32", "blend_mode", "ED+0x5c4: shader suffix _bm when DAT_140725640[v] (v 4,5,6); copied to every "
                                 "renderer +0x88 (389680 / 38c510 / 3902c0)"),
    (0x5b8, "u32x2", "uv_flip_mode", "372ef0 via 3774c0: U, V: 1 flip, 2 random flip"),
    (0x5c0, "layers", "texture_layers", "8 x 0x128 (371220 copy); slot order DAT_140725500"),
    (0xf00, "blk0x1e0", "fields", "371540 copy; force-field modules built by 381e50, enabled per bit of "
                                  "field_enable by 382000; vtables 74e978.. (init slot0, update slot1)"),
    (0xf04, "rv", "accel_mul", "Accel 3825e0/382640: speed = 389160(speed, mul, add, c+1, dt), i.e. speed = "
                               "a*speed + b per frame with a = mul*(c+1), b = add*(c+1), repeated int(dt) times"),
    (0xf1c, "rv", "accel_add", "Accel, see accel_mul"),
    (0xf34, "rv", "accel_c", "Accel, see accel_mul (factor c+1)"),
    (0xf4c, "u32", "gravity_flags", "Gravity 3826c0: 0x100 = add dir*force to the velocity +0x68, else bend the "
                                    "particle direction +0x3c / speed +0x48"),
    (0xf50, "f32x3", "gravity_dir", "Gravity 3826c0 (normalised when bending)"),
    (0xf5c, "rv", "gravity_force", "Gravity 382690: per-particle increment; force += inc * p+0x88, applied * p+0x84 "
                                   "(curve 0x118 gravity_force)"),
    (0xf74, "u32", "wind_flags", "Wind 382870: 0x100 = add to velocity +0x68, else to position +0x30"),
    (0xf78, "f32x3", "wind_dir", "Wind 382870 (normalised)"),
    (0xf84, "f32", "wind_force", "Wind 382860 (curve 0x119 wind_force)"),
    (0xf88, "u32", "wind_mode", "Wind 382870: 1 / 2 mix with the instance vector at +0x1c..+0x28 when its flag 4 is set"),
    (0xf98, "blk0x34", "spin", "Spin 3831c0/383200/382a60: +4 i16 axis mode 0/1/2, +6 i16 centre (1 = root +0x114, "
                               "else emitter +0x30), +0xc/+0x10/+0x14 (/60)/+0x18 floats of 382a60 (not named)"),
    (0xfa0, "f32", "spin_init", "Spin 3831c0 -> module +0x10"),
    (0xfb4, "rv", "spin_anglevelocity", "Spin 383200: RV * p+0x88 (curve 0x11a spin_anglevelocity)"),
    (0xfcc, "u32", "reflect_flags", "Reflection 383320/3834c0: 0x200 plane follows the particle +0x27c, 0x100, 0x400"),
    (0xfd0, "f32x3", "reflect_plane_pos", "Reflection 3834c0"),
    (0xfdc, "f32x3", "reflect_plane_rot", "Reflection 383320: degrees -> plane normal"),
    (0xfe8, "f32x2", "reflect_bounce", "Reflection 3834c0: two factors on the reflected velocity (normal/tangent: "
                                       "not traced which is which)"),
    (0xff0, "u32", "homing_flags", "Homing 383d30: 0x100 target offset in emitter space"),
    (0xff4, "u32", "homing_target", "Homing 383d30: 0 emitter position, else the instance target vector"),
    (0xff8, "u32", "homing_falloff", "Homing 383a90: 0 linear, 1 squared (1 - dist/steer_radius)"),
    (0xffc, "f32", "homing_accel", "Homing 383990: force += homing_accel * p+0x88, velocity +0x74 += dir*force*p+0x84"),
    (0x1004, "f32", "homing_hit_radius", "Homing 383a90: particle dies inside it (376770)"),
    (0x1008, "f32", "homing_hit_angle", "Homing 383a90: degrees, 0 or >= 360 = any"),
    (0x100c, "f32x3", "homing_offset", "Homing 383d30: added to the target"),
    (0x1018, "f32", "homing_steer_radius", "Homing 383a90"),
    (0x101c, "f32", "homing_steer", "Homing 383a90: direction blend weight (clamped to 1)"),
    (0x1020, "u32", "quake_flags", "Quake 383ea0: 0x100 offset kept in the module (particle flag 0x400), ramped by time/period or curve 0x11e; else added to the position every frame"),
    (0x1024, "f32x3", "quake_amp", "Quake 383ea0: random +-amp per axis"),
    (0x1030, "f32", "quake_period", "Quake 383ea0: frames (x frame factor), > 0 enables"),
    (0x1034, "rv", "quake_force", "Quake 383e60 (curve 0x11d quakeforce)"),
    (0x1050, "f32x3", "random_amp", "Random 3841f0"),
    (0x105c, "f32", "random_interval", "Random 3841f0: frames (x frame factor), > 0 enables"),
    (0x1060, "rv", "random_force", "Random 3841b0 (curve 0x11f randforce)"),
    (0x1094, "f32", "circulation_f1094", "Circulation 384610: > 0 enables a bounds test (meaning not traced)"),
    (0x1098, "u32", "circulation_count", "Circulation 3845f0: particle index % count"),
    (0x10b8, "u32", "field_enable", "382000: 1 Accel, 2 Gravity, 4 Wind, 8 Spin, 0x10 Reflection, 0x20 Homing, "
                                    "0x40 Quake, 0x80 Random, 0x100 Circulation"),
    (0x10e0, "rv", "initial_speed", "377960: RV(ED+0x10f0) * emitter instance+0x514 -> particle+0x48"),
    (0x1110, "f32x3", "velocity_scale", "377960: ED+0x1120.. -> particle+0x4c..+0x54 (curves 0x104..0x106)"),
    (0x111c, "f32x2", "f111c", "36f270 default -10000, 10000"),
    (0x1124, "rv3", "rotation", "377960: ED+0x1134/0x114c/0x1164 initial rotation x/y/z, degrees"),
    (0x116c, "rv3", "rotation_velocity", "377960: ED+0x117c.. -> particle+0x1b8/0x1d0/0x1e8 (curves 0x108..0x10a); "
                                         "371b00 sets flags bit5 when any is non-zero"),
    (0x11b4, "rv3", "rv3_11b4", "377960: ED+0x11c4.. -> particle+0x264..0x26c (meaning not traced)"),
    (0x11fc, "u32", "u11fc", "ED+0x120c: 3768e0 (== 0), 3778e0 (!= 2); 36f270 default 1"),
    (0x1208, "u32", "u1208", "376660: != 0 sets particle flag 1 (ED+0x1218)"),
    (0x1228, "f32", "f1228", "376660: > 0 sets particle flag 2 (ED+0x1238)"),
    (0x1230, "f32", "scale_by_movement", "377960: ED+0x1240 -> particle+0x2c4 (curve 0x114 scalebymovement)"),
    (0x123c, "blk0x198", "model", "renderer 5 model: 381a50 / 381790"),
    (0x1250, "str260", "model_path", "editor path (model\\\\x.DAE)"),
    (0x1354, "str128", "model_name", "381790: 'mdl' entry by filename hash (Traverser_type_filename)"),
    (0x13e4, "f32x2", "ring_r", "3787f0 (renderer 1): ED+0x13f4/0x13f8 -> curves 0x10d/0x10e ring_r0/ring_r1"),
    (0x13f4, "f32x2", "ring_h", "3787f0: ED+0x1404/0x1408 -> curves 0x10f/0x110 ring_h0/ring_h1"),
    (0x1404, "f32x4", "ring_color0", "3787f0: 11c0c0 float4 -> rgba8 (alpha: curve 0x111 ring_alpha0)"),
    (0x1414, "f32x4", "ring_color1", "3787f0 (curve 0x112 ring_alpha1)"),
    (0x1424, "f32x4", "ring_color2", "3787f0 (curve 0x113 ring_alpha2)"),
    (0x146c, "blk0x8c", "blk_146c", "36fcb0 copy; not traced"),
    (0x1528, "u32", "curve_count", "371a00 loops 387a10 + 387730"),
    (0x152c, "u32", "child_count", "371a00 recursion (child emitters)"),
]

LAYER = [  # texture layer, 0x128 bytes (371220); index into the effect's texture records
    (0x00, "i32", "texture", "3774c0 / 374bb0 / 3851c0: < 0 unused, else index into the 0x230 texture records"),
    (0x04, "i32", "uv_div_u", "372490: sprite-sheet columns; frames = cols * rows, animation only when >= 2"),
    (0x08, "i32", "uv_div_v", "372490: sprite-sheet rows; cell uv = table DAT_140bbaa70[div] + index into DAT_140bb6a70"),
    (0x0c, "u32", "anim_mode", "372490: 0 fixed frame (random start), 1 by life fraction, 2 loop by time, 3 once "
                               "(clamp at last), 4 loop with a random frame each cycle"),
    (0x10, "i32", "anim_fps", "372490 modes 2-4: frame = int(anim_fps * particle_age_frames / 60)"),
    (0x14, "f32", "scroll_u", "372300: /60 -> layer+0x1c (curve 0x200 velocity_u)"),
    (0x18, "f32", "scroll_v", "372300: /60 -> layer+0x20 (curve 0x201 velocity_v)"),
    (0x1c, "i32", "anim_seq_len", "372490: > 0 = play anim_seq (this many entries) instead of 0..frames-1"),
    (0x20, "i8x32", "anim_seq", "372490: frame numbers (signed char) of the custom sequence; 371220 copies 0x20 bytes"),
    (0x40, "u32x2", "flip_mode", "372ef0: U, V: 1 flip, 2 random flip (xor with the emitter flip)"),
    (0x48, "u32", "uv_rotate_dir", "372300: 2 = random sign of the rotation (-1)"),
    (0x50, "u32", "flags", "bit0 enabled (3774c0, 384c30), bit1 uniform UV scale (372300, curves 0x206/0x207), "
                          "bit 0x100 shader _od (384d60), 0x400 (3851c0) per-layer constant at +0xf8"),
    (0x54, "f32", "uv_rotate_velocity", "372300: /60 -> +0xc8 (curve 0x203 uvrotatevelocity)"),
    (0x58, "f32", "texextend0", "372300 -> +0xd8 (curve 0x208 texextend0)"),
    (0x68, "rv", "texextendrnd", "372300 -> +0xe0 (curve 0x209 texextendrnd)"),
    (0x80, "rv", "uv_rotate", "372300 -> +0xb0 (curve 0x202 uvrotate)"),
    (0x98, "rv", "u_offset", "372300 -> +0x38 (curve 0x204 uofs)"),
    (0xb0, "rv", "v_offset", "372300 -> +0x50 (curve 0x205 vofs)"),
    (0xc8, "f32x2", "uv_scale", "372300 -> +0x2c/+0x30 (curves 0x206 uscl / 0x207 vscl)"),
    (0xd0, "f32x2", "uv_pivot", "372960: centre of the UV scale and the UV rotation (default 0.5, 0.5)"),
    (0xd8, "u32", "ud8", "38fd20 copies +0xd8 into the model sampler record"),
    (0xe4, "u32x2", "ue4", "38fd20 copies +0xe4/+0xe8 into the model sampler record"),
    (0xf8, "f32x4", "const_f8", "3851c0: shader constant when flags & 0x400"),
    (0x108, "u16", "uv_scale_by_particle", "372960: != 0 multiplies uv_scale by a particle size component"),
    (0x10a, "u8x2", "uv_scale_by_particle_axis", "372960: U, V: 0/1/2 = particle +0x270/+0x274/+0x278 "
                                                 "(scale component; which of width/height/depth not traced)"),
]
LAYER_SLOTS = ["base", "slot1", "tFlowMap", "tCutMap", "tAlphaMap", "tMaskMap", "tGradMap", "tFresnelMap"]  # 725500

TEXREC = [  # texture record, 0x230 bytes (371ed0 copy into a 0x358 node at +0x10; defaults 351f50)
    (0x000, "u32", "magic_beef5555", "351f50 default"),
    (0x004, "str260", "name", "371f90: ResTex by this name (efxa 'tex' entry, else a texture registered from "
                              "ef_common.pac by 106af0)"),
    (0x108, "str260", "path", "editor path"),
    (0x20c, "u32", "flag_20c", "371f90: load flags = ~(v << 3) & 8 (| 1 by caller)"),
    (0x210, "u8x32", "tail", "371ed0 bytewise copy"),
]

# curve parameter tables at 725870: {name ptr, default f32, signed u32, min, max, ..., dirty mask, group}
CURVE_PARAMS = {
    0: ["ejection", "angle", "ejectionscale", "scalecoef", "velcoef", "radiantcoef", "rotvelcoef"],
    1: ["scale", "width", "height", "depth", "velocityscale_x", "velocityscale_y", "velocityscale_z", "velocityscale",
        "rotationvelocity_x", "rotationvelocity_y", "rotationvelocity_z", "rotationvelocity", "modelanimprog",
        "ring_r0", "ring_r1", "ring_h0", "ring_h1", "ring_alpha0", "ring_alpha1", "ring_alpha2", "scalebymovement",
        "rotationangle_x", "rotationangle_y", "rotationangle_z", "gravity_force", "wind_force", "spin_anglevelocity",
        "spinouter", "homing_force", "quakeforce", "quakeinterp", "randforce", "litintensity", "litrange",
        "litspotangle"],
    2: ["velocity_u", "velocity_v", "uvrotate", "uvrotatevelocity", "uofs", "vofs", "uscl", "vscl", "texextend0",
        "texextendrnd"],
    3: ["alpha", "color", "color_r", "color_g", "color_b", "colorscale", "luminancescale", "interpcolor",
        "interpcolor_r", "interpcolor_g", "interpcolor_b"],
    4: ["position", "rotation", "scale", "position_x", "position_y", "position_z", "rotation_x", "rotation_y",
        "rotation_z", "scale_x", "scale_y", "scale_z"],
}
CURVE_GROUP = {0: "emitter (375xxx)", 1: "particle (376e00)", 2: "texture layer (376e00, layer = byte +5)",
               3: "colour (375db0)", 4: "emitter transform (386810)"}
EASING = ["linear", "sine_in", "sine_out", "sine_inout", "quad_in", "quad_out", "quad_inout", "cubic_in",
          "cubic_out", "cubic_inout", "expo_in", "expo_out", "expo_inout", "bounce_in", "bounce_out", "bounce_inout",
          "circ_in", "circ_out", "circ_inout", "elastic_in", "elastic_out", "elastic_inout", "back_in", "back_out",
          "back_inout", "step"]  # table 5984c0, called by c81f0 with the segment's end key +0xc
CURVE_TIME = {0: "life (t = age / life, 0 when life <= 0)", 1: "frames (t = age / period)",
              2: "loop (t = (int(age) % period) / period)"}  # 3731e0; age/life = particle +0x90/+0x8c

# --------------------------------------------------------------------------------------------------------------------
# reading


def _val(b, o, t):
    if t == "u8":
        return b[o]
    if t == "i8":
        return struct.unpack_from("<b", b, o)[0]
    if t == "u16":
        return struct.unpack_from("<H", b, o)[0]
    if t == "u32":
        return struct.unpack_from("<I", b, o)[0]
    if t == "i32":
        return struct.unpack_from("<i", b, o)[0]
    if t == "f32":
        return _f(struct.unpack_from("<f", b, o)[0])
    if t.startswith("str"):
        return b[o:o + int(t[3:])].split(b"\0")[0].decode("cp932", "replace")
    if t == "rv":
        v = struct.unpack_from("<ffIIff", b, o)
        return dict(zip(RV_NAMES, [_f(v[0]), _f(v[1]), v[2], v[3], _f(v[4]), _f(v[5])]))
    if t == "rv3":
        return [_val(b, o + 0x18 * i, "rv") for i in range(3)]
    if "x" in t and not t.startswith("blk"):
        bt, n = t.split("x")
        sz = {"u8": 1, "i8": 1, "u16": 2, "u32": 4, "i32": 4, "f32": 4}[bt]
        return [_val(b, o + sz * i, bt) for i in range(int(n))]
    raise ValueError(t)


def _f(x):
    return float("%.7g" % x)


def _size(t):
    if t.startswith("str"):
        return int(t[3:])
    if t.startswith("blk"):
        return int(t[3:], 16)
    if t == "rv":
        return 0x18
    if t == "rv3":
        return 0x48
    if t == "layers":
        return 8 * 0x128
    if "x" in t:
        bt, n = t.split("x")
        return {"u8": 1, "i8": 1, "u16": 2, "u32": 4, "i32": 4, "f32": 4}[bt] * int(n)
    return {"u8": 1, "i8": 1, "u16": 2, "u32": 4, "i32": 4, "f32": 4}[t]


def _dw(b, o):
    """display of an untraced dword: int when it looks like a small int / -1 / flag word, else float (heuristic for
    display only; FORMAT.md)."""
    u = struct.unpack_from("<I", b, o)[0]
    if u < 0x10000 or u == 0xffffffff or (u >> 23) & 0xff in (0, 0xff):
        return u if u != 0xffffffff else -1
    return _f(struct.unpack_from("<f", b, o)[0])


def fields(b, table, size, skip=()):
    """named fields of the table plus every other non-zero dword as 'x<off>' (unnamed, see FORMAT.md)."""
    out, cover = {}, set()
    for o, t, name, _src in table:
        if t in ("layers",) or t.startswith("blk") or name in skip:
            if t.startswith("blk"):
                cover |= set(range(o, o + _size(t)))  # sub-blocks: named fields inside are still listed
            continue
        out[name] = _val(b, o, t)
        cover |= set(range(o, o + _size(t)))
    for o in range(0, size, 4):
        if o not in cover and b[o:o + 4] != b"\0\0\0\0":
            out["x%03x" % o] = _dw(b, o)
    for o, t, name, _src in table:  # sub-block raw words that no named field covers
        if t.startswith("blk"):
            named = set()
            for o2, t2, n2, _ in table:
                if o <= o2 < o + _size(t) and not t2.startswith("blk"):
                    named |= set(range(o2, o2 + _size(t2)))
            raw = {"x%03x" % k: _dw(b, k) for k in range(o, o + _size(t), 4)
                   if k not in named and b[k:k + 4] != b"\0\0\0\0"}
            if raw:
                out[name + "_raw"] = raw
    return out


def parse_curve(d, q):
    """curve record (387730 copies 0x20 bytes into the 0x58 curve node at +0x10, keys into a vector):
    0x00 u32 0xbeef3333, 0x04 u8 enabled (376e00 skips 0), 0x05 u8 texture layer (387a10 param, type 2),
    0x0c u32 id = group << 8 | param (387a10 list = (id >> 8) & 0xf), 0x14 u32 time mode (3731e0), 0x18 i32 period
    frames, 0x1c u32 key count; keys 16 bytes: u32 0xbeef4444, f32 t (0..1), f32 value, u32 easing of the segment
    that ends at this key (c81f0). Evaluation 3730e0: before key 0 / after the last key the end value; result clamped
    to >= 0 unless the parameter is signed (table +0xc)."""
    magic, en, layer, cid, tmode, period, nk = (struct.unpack_from("<I", d, q)[0], d[q + 4], d[q + 5],
                                                struct.unpack_from("<I", d, q + 0xc)[0],
                                                *struct.unpack_from("<IiI", d, q + 0x14))
    grp, par = (cid >> 8) & 0xf, cid & 0xff
    names = CURVE_PARAMS.get(grp, [])
    keys = []
    for k in range(nk):
        km, t, v, ease = struct.unpack_from("<IffI", d, q + 0x20 + 16 * k)
        assert km == 0xbeef4444, hex(km)
        keys.append(dict(t=_f(t), value=_f(v), easing=EASING[ease] if ease < len(EASING) else ease))
    assert magic == 0xbeef3333, hex(magic)
    c = dict(id="0x%03x" % cid, param=names[par] if par < len(names) else "?%d" % par, group=CURVE_GROUP.get(grp),
             enabled=en, time_mode=CURVE_TIME.get(tmode, tmode), period=period, keys=keys)
    if grp == 2:
        c["layer"] = layer
    raw = {"x%02x" % o: _dw(d, q + o) for o in (0x08, 0x10) if d[q + o:q + o + 4] != b"\0\0\0\0"}
    if d[q + 6:q + 8] != b"\0\0":
        raw["x06"] = struct.unpack_from("<H", d, q + 6)[0]
    if raw:
        c["raw"] = raw
    return c, q + 0x20 + 16 * nk


def parse_emitter(d, p, depth=0):
    r = d[p:p + 0x1530]
    em = dict(offset=p, depth=depth)
    em.update(fields(r, EMITTER, 0x1530, skip=("texture_layers",)))
    layers = []
    for i in range(8):
        lo = 0x5c0 + 0x128 * i
        lr = r[lo:lo + 0x128]
        if struct.unpack_from("<i", lr, 0)[0] < 0 and not lr[0x50] & 1:
            continue
        L = dict(slot=i, slot_name=LAYER_SLOTS[i])
        L.update(fields(lr, LAYER, 0x128))
        layers.append(L)
    em["texture_layers"] = layers
    ncur, nch = struct.unpack_from("<II", r, 0x1528)
    q = p + 0x1530
    curves = []
    for _ in range(ncur):
        c, q = parse_curve(d, q)
        curves.append(c)
    em["curves"] = curves
    if struct.unpack_from("<I", r, 0x4d8)[0] == 5:
        # 381b50: {u32 enabled, u32 slot mask, u32 ?, pad}; if enabled, per set bit of 8 a 0x110 slot:
        # char[0x100] name, u32 +0x100, u16 +0x104 'anm' id (381a50 looks it up in the efxa archive)
        en, mask, x8 = struct.unpack_from("<IIi", d, q)
        blk = dict(enabled=en, slot_mask=mask, x08=x8, slots=[])
        q += 0x10
        if en:
            for k in range(8):
                if mask >> k & 1:
                    blk["slots"].append(dict(slot=k, name=d[q:q + 0x100].split(b"\0")[0].decode("cp932", "replace"),
                                             x100=struct.unpack_from("<I", d, q + 0x100)[0],
                                             anm_id=struct.unpack_from("<H", d, q + 0x104)[0]))
                    q += 0x110
        em["model_anim"] = blk
    children = []
    for _ in range(nch):
        c, q = parse_emitter(d, q, depth + 1)
        children.append(c)
    em["children"] = children
    return em, q


def parse_efx(d):
    hdr = fields(d[:0x180], HEADER, 0x180)
    ne, nt = struct.unpack_from("<II", d, 0xfc)
    q = 0x180
    emitters = []
    for _ in range(ne):
        e, q = parse_emitter(d, q)
        emitters.append(e)
    textures = []
    for i in range(nt):
        t = fields(d[q:q + 0x230], TEXREC, 0x230)
        t["index"] = i
        textures.append(t)
        q += 0x230
    assert q == len(d), ("size mismatch", hex(q), hex(len(d)))
    return dict(header=hdr, emitters=emitters, textures=textures)


def parse_efxa(b):
    a = arc(b)
    assert a["name"] == "FirehawkArchiveDatas", a["name"]
    efx = [e for e in a["entries"] if e["tag"] == "efx"]
    assert len(efx) == 1
    out = parse_efx(efx[0]["data"])
    out["archive"] = [dict(tag=e["tag"], id=e["id"], name=e["name"], size=len(e["data"]),
                           hash_ok=(e["hash"] == name_hash(e["name"])) if e["tag"] != "efx" else None)
                      for e in a["entries"]]
    return out, a


# --------------------------------------------------------------------------------------------------------------------
# textures


def btx_png(btx, path):
    sys.path.insert(0, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"))
    from tex2png import decode   # btx -> PIL image (formats 0/1/7/9/13/16), level 0
    decode(btx).save(path)


def common_textures(common=COMMON):
    return {os.path.splitext(e["name"])[0].lower(): e["data"] for e in ef_pac(common)[1]["entries"]
            if e["data"][:4] == b"btx\0"}


def dump(out_dir, src, png=True):
    if os.path.exists(src):
        name, b = os.path.splitext(os.path.basename(src))[0], open(src, "rb").read()
    else:
        name, b = efxa_by_id(int(src))
        if b is None:
            print("effect id %s: not in ef.pac" % src)
            return None
        name = os.path.splitext(name)[0]
    eff, a = parse_efxa(b)
    os.makedirs(out_dir, exist_ok=True)
    own = {e["name"].lower(): e for e in a["entries"] if e["tag"] == "tex"}
    com = None
    for t in eff["textures"]:
        n = t["name"].lower()
        if n in own:
            t["source"] = "efxa tex"
            data = own[n]["data"]
        else:
            com = com if com is not None else common_textures()
            data = com.get(n)
            t["source"] = "ef_common.pac" if data else "missing"
        if data and png:
            fn = "%s__%s.png" % (name, t["name"])
            btx_png(data, os.path.join(out_dir, fn))
            t["png"] = fn
            w, h = struct.unpack_from("<HH", data, 8)
            t["btx"] = dict(width=w, height=h, format=data[0x10], mips=data[0x12] + 1)
    for e in a["entries"]:
        if e["tag"] == "mdl":
            fn = "%s__%s.bmar" % (name, e["name"])
            open(os.path.join(out_dir, fn), "wb").write(e["data"])
    with open(os.path.join(out_dir, name + ".json"), "w", encoding="utf8") as f:
        json.dump(eff, f, ensure_ascii=False, indent=1)
    return name


def main(argv):
    if not argv or argv[0] in ("-h", "--help"):
        print(__doc__)
        return
    if argv[0] == "ids":
        for e in ef_pac()[0]["entries"]:
            print(e["id"], e["name"])
    elif argv[0] == "check":
        bad = 0
        for e in ef_pac()[0]["entries"]:
            try:
                parse_efxa(e["data"])
            except Exception as ex:  # report and go on
                bad += 1
                print("FAIL", e["name"], ex)
        print("checked", len(ef_pac()[0]["entries"]), "failed", bad)
    elif argv[0] == "dump":
        for s in argv[2:]:
            n = dump(argv[1], s)
            if n:
                print("dumped", s, n)


if __name__ == "__main__":
    main(sys.argv[1:])
