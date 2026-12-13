"""Experiment: put a SIFAS (Unity) stage into the SIFAC arcade as a NEW stage file (nothing existing is changed).

Approach: re-use arcade stage st018 as a template and swap its contents.
  * Geometry: the SIFAS stage is one mesh "ground" with 5 sub-meshes. Opaque parts (sub-meshes 0 and 4) go into the
    template mesh "bg_stage" (format 0x481129: lightmapped, material "floor"); cut-out parts (1, 2, 3) into
    "bg_tree_001" (format 0x480129, material "tree_001", alpha-tested foliage). All other template meshes are hidden
    (index buffers zeroed = degenerate triangles). Their nodes get an identity transform.
  * Coordinates: Unity is left-handed Y-up; arcade meshes are 3ds Max Z-up (node bml_axisNode rotates them to Y-up).
    max = (-x, -z, y). That is a reflection, but Unity's front faces are clockwise (left-handed) and the arcade's are
    counter-clockwise (right-handed), so the two flips cancel and the index order stays (a, b, c). Swapping it made
    every single-sided (opaque) face back-facing: only the double-sided cut-out material showed in the first test.
  * Textures: the 4 arcade textures used by those materials are replaced by uncompressed BGRA8 btx (format 0, 1 mip, as
    the arcade's card-art textures): floor <- stageA main, tree <- stageB main, both lightmaps <- SIFAS lightmap x2
    (Unity mobile lightmaps are "dLDR", stored at half brightness; arcade lightmaps are stored at full brightness:
    median 177-249 vs SIFAS 80).
  * Lost on purpose (no arcade equivalent we can author yet): emissive glow, cube-map reflections, LED panels, the
    song-synced stage effects (SIFAS timeline), particles.
  * motion.pac / data.pac / camera.pac come from the viewer's st090 (a stripped st018), so no st018 balloons/lasers.

usage: python sifas_stage.py EXTRACT_DIR ST018.pac ST090.pac OUT.pac
EXTRACT_DIR holds ground.json (UnityPy mesh arrays) and the stage textures as PNG (see extract step in the notes).
"""
import json, math, os, struct, sys
from PIL import Image
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "costume_port"))
from ps4cos import arc_rebuild

# template mesh slot -> (SIFAS "ground" sub-meshes, lightmapped). Sub-meshes: 0 A (opaque), 1 B_cut (cut-out), 2 B1_cut_emi
# and 3 B2_cut_emi (light strands, emissive 1 / 2), 4 A2.
# SIFAS_BULBS=1 (experimental, see ANALYSIS.md "tree lights"): the light strands are split by the emissive mask, their
# bulbs go to their own slots (tree_003 / tree_004 materials) so a material animation can make them glow (sifas_fx.py
# with stages/st091_snow_halation.py LIGHTS = True); the rest of their pixels go to tree_002.
# (Build stage 91 with SIFAS_BULBS=1 and SIFAS_LED_DIR=<extraction dir>.)
SPLIT_BULBS = os.environ.get("SIFAS_BULBS") == "1"
SLOTS = {"bg_stage": ((0, 4), True), "bg_tree_001": ((1, 2, 3), False)}
if SPLIT_BULBS:
    SLOTS.update({"bg_tree_001": ((1,), False), "bg_tree_002": ((2, 3), False),
                  "bg_tree_003": ((2,), False), "bg_tree_004": ((3,), False)})
EMI_MASK = "bg0004_01_stageB_emi"
BULB_LEVEL = 96          # emissive mask luminance from which a pixel counts as a bulb
HALO_LEVEL = int(os.environ.get("SIFAS_HALO", 16))  # from here up to BULB_LEVEL: halo, dithered into the bulb layer (see
                         # bulb_mask); SIFAS_HALO=96 turns the dither off (it showed as white speckles around the trees)
BULB_DIM = float(os.environ.get("SIFAS_BULB_DIM", 0.2))           # bulbs become dim grey (SIFAS replaces their colour by the emission colour x intensity);
                         # the glow animation adds the light colour
LM_SCALE_OFFSET = (1.0, 1.0, -0.0014606027398258448, 0.0)     # MeshRenderer m_LightmapTilingOffset of "ground"
TEX = {"tx_bg_stage_floor_002.btx": "bg0004_01_stageAalp_main", "tx_bg_tree_001.btx": "bg0004_01_stageBalp_main",
       "tx_stage_LightingMap.btx": "bg0004_01_s1_lm", "bg_wall_001LightingMap.btx": "bg0004_01_s1_lm"}
if SPLIT_BULBS:
    TEX.update({"tx_bg_tree_002.btx": ("bg0004_01_stageBalp_main", "nobulb"),
                "tx_bg_tree_003.btx": ("bg0004_01_stageBalp_main", "bulb"),
                "tx_bg_tree_004.btx": ("bg0004_01_stageBalp_main", "bulb")})
# Other SIFAS stages: EXTRACT_DIR/layout.json replaces the bg0004 tables above (sifas_extract.py writes materials.json
# with each sub-mesh's material / textures / UV range to write it from):
#   {"slots": {template mesh: [[sub-meshes], lightmapped]}, "tex": {template btx: SIFAS texture name},
#    "lm_scale_offset": [sx, sy, ox, oy]}
if len(sys.argv) > 1 and os.path.exists(os.path.join(sys.argv[1], "layout.json")):
    _lay = json.load(open(os.path.join(sys.argv[1], "layout.json")))
    SLOTS = {k: (tuple(v[0]), v[1]) for k, v in _lay["slots"].items()}
    TEX = dict(_lay["tex"])
    TEX_MUL = dict(_lay.get("tex_mul", {}))
    LM_SCALE_OFFSET = tuple(_lay.get("lm_scale_offset", (1.0, 1.0, 0.0, 0.0)))
    SPLIT_BULBS = False
    # "props": stage-effect props (sifas_props.py props.json, path "props_dir" relative to EXTRACT_DIR), one entry per
    # template slot: {"slot": template mesh (stride 48), "groups": [SIFAS material names], "btx": that slot's texture,
    # "img": PNG in props_dir/tex (or "led" = baked LED palettes, see LED_SLOTS), "alpha": "keep" | "lum" (additive
    # texture -> alpha from brightness, for the alpha-tested slots) | "opaque", "led_band": N (LED panels only)}
    PROPS = _lay.get("props", [])
    PROPS_DIR = os.path.join(sys.argv[1], _lay.get("props_dir", "props"))
    LED_PALETTES = _lay.get("led_palettes", [])
else:
    PROPS, PROPS_DIR, LED_PALETTES, TEX_MUL = [], None, [], {}

# SIFAS_LED_DIR=<extraction dir> adds the 3 SIFAS LED panels (mesh/LED_panel_0N.json, tex/tex_cpl_led_p0N_*.png) in
# the st018 flower_001..003 slots (the monitor screens ignore their texture). SIFAS colours each LED from a palette: column = per-vertex id (UV1.x * 256) +
# _Shift, row = -_Speed * time (scrolls, wraps). The arcade samples one texture with one UV, so the palettes are baked
# into each slot's texture, turned on its side: U = palette row (the scroll axis, wraps), V = LED_BANDS * 256 columns
# (band per panel). Per-vertex UV = (0, column centre); the material animation's UV offsets (pid 4 U = scroll,
# pid 5 V = shift / LED_TEX_H) do the rest. The bulb-dot mask (UV0) is dropped: each LED piece is a solid colour.
LED_DIR = os.environ.get("SIFAS_LED_DIR")
LED_SLOTS = {"flower_001": ("LED_panel_01", "tex_cpl_led_p01_so0011_01", "flower_001"),
             "flower_002": ("LED_panel_02", "tex_cpl_led_p02_so0011_01", "flower_002"),
             "flower_003": ("LED_panel_03", "tex_cpl_led_p03_so0011_01", "flower_003")}
LED_TEX = ("flower_001.btx", "flower_002.btx", "flower_003.btx")     # all get the same baked palettes
LED_PARENTS = ("flower_set",)        # st018 parent node of the flower_00N slots (has its own offset)
LED_TEX_W, LED_TEX_H = 64, 1024      # 64 samples per palette cycle; 3 bands of 256 columns (+ padding)
LED_OFF_COLUMN = 255                 # black in every band: shift here to switch a panel off
WHITE_MATERIAL = bytes.fromhex("000000ffffffffffffffffff000000ff")   # MATE colours, the grey diffuse made white


# ---------- ARC helpers ----------
def recs(b, base=0):
    n = struct.unpack_from("<H", b, base + 6)[0]
    offs = struct.unpack_from("<%dI" % n, b, base + 0x30)
    r = base + ((0x30 + 4 * n + 31) // 32 * 32); out = []
    for i in range(n):
        nl = struct.unpack_from("<H", b, r + 0xE)[0]
        name = b[r + 0x14:r + 0x14 + nl - 1].decode("latin1"); r += 0x14 + nl
        while len(out) + 1 < n and r < base + offs[0] and b[r] == 0:
            r += 1
        s = base + offs[i]; size, hl = struct.unpack_from("<IH", b, s)
        out.append((name, s + hl, size))
    return out


def find_align(arc):
    for a in (0x80, 0x40, 0x20, 0x10, 0x8, 0x4):
        if arc_rebuild(arc, {}, a) == arc:
            return a
    raise SystemExit("ARC alignment not found")


# ---------- f16 ----------
def h(x):
    return struct.pack("<e", max(-65504.0, min(65504.0, x)))


# ---------- BML editing ----------
def chunks(P):
    out, pos = [], 0
    while pos + 12 <= len(P):
        tag = P[pos:pos + 4]; size = struct.unpack_from("<I", P, pos + 4)[0]
        out.append([pos, tag, size])
        if tag == b"\0\0\0\0":
            break
        pos = (pos + 12 + size + 3) & ~3
    return out


def edit_bml(P, new_meshes, bounds, mat_colours=None, reset_nodes=()):
    """new_meshes: {mesh name: (vb bytes, ib bytes, nvtx, nidx)}. Hides every other mesh; resizes DATA chunks.
    mat_colours: {material name: 16 colour bytes at MATE +0x10}. reset_nodes: parent nodes of replaced meshes whose
    transform must become identity too (the replaced meshes' own nodes always are)."""
    P = bytearray(P)
    ch = chunks(P)
    cs = lambda o: bytes(P[o:P.index(b"\0", o)]).decode("latin1")
    for c in ch:
        if c[1] == b"MATE" and mat_colours and cs(struct.unpack_from("<Q", P, c[0] + 12)[0]) in mat_colours:
            P[c[0] + 28:c[0] + 44] = mat_colours[cs(struct.unpack_from("<Q", P, c[0] + 12)[0])]
    pof = [c for c in ch if c[1] == b"POF0"][0]
    ents = list(struct.unpack_from("<%dI" % (pof[2] // 4 - 1), P, pof[0] + 16))
    data_at = {c[0] + 12: c for c in ch if c[1] == b"DATA"}
    cstr = lambda o: bytes(P[o:P.index(b"\0", o)])
    node_by_name = {}
    for c in ch:
        if c[1] == b"NODE":
            node_by_name[cstr(struct.unpack_from("<Q", P, c[0] + 12)[0])] = c[0] + 12
    resize = {}
    for c in ch:
        if c[1] != b"MESH":
            continue
        body = c[0] + 12
        name_at, vb, ib, cr = struct.unpack_from("<4Q", P, body)
        name = cstr(name_at).decode()
        nidx, nvtx = struct.unpack_from("<II", P, body + 0x50)
        stride = struct.unpack_from("<H", P, body + 0x5A)[0]
        if name not in new_meshes:
            P[ib:ib + 2 * nidx] = bytes(2 * nidx)
            continue
        nvb, nib, nv, ni, nbounds = new_meshes.pop(name)
        assert len(nvb) == nv * stride, (name, len(nvb), nv, stride)
        assert struct.unpack_from("<QQ", P, cr) == (nvtx, nidx)
        struct.pack_into("<II", P, body + 0x50, ni, nv)
        struct.pack_into("<QQ", P, cr, nv, ni)
        resize[vb] = nvb; resize[ib] = nib
        nb = node_by_name[name.encode()]
        struct.pack_into("<9f", P, nb + 0x10, 0, 0, 0, 1, 1, 1, 0, 0, 0)
        # NODE +0x34: local box min, max, sphere centre, radius (10 floats); the game culls the mesh with it
        struct.pack_into("<10f", P, nb + 0x34, *nbounds)
    assert not new_meshes, new_meshes
    if reset_nodes == "ALL":
        reset_nodes = [n.decode() for n in node_by_name if b"axis" not in n.lower()]
        print("reset nodes:", len(reset_nodes), "kept:", [n for n in node_by_name if b"axis" in n.lower()])
    for name in reset_nodes:
        struct.pack_into("<9f", P, node_by_name[name.encode()] + 0x10, 0, 0, 0, 1, 1, 1, 0, 0, 0)
    # SIFAS_START_HIDDEN=node,node: rest scale 0 (NODE +0x1C). Before the song's first gimmick event no stage animation
    # runs, so ANVS keys can't hide them; the stage config gives these nodes ANSK scale keys (1, 1, 1) instead.
    for name in filter(None, os.environ.get("SIFAS_START_HIDDEN", "").split(",")):
        struct.pack_into("<3f", P, node_by_name[name.encode()] + 0x1C, 0, 0, 0)
    mdl =[c for c in ch if c[1] == b"MDL\0"][0]
    struct.pack_into("<10f", P, mdl[0] + 12, *bounds)

    # rebuild with resized DATA chunks; every size delta is a multiple of 64, so later alignments are kept
    out = bytearray(); shifts = []; delta = 0
    for k, c in enumerate(ch):
        nxt = ch[k + 1][0] if k + 1 < len(ch) else len(P)
        body = c[0] + 12
        if body in resize:
            new = resize[body]; old = c[2]
            d = len(new) - old
            d = -((-d) // 64) * 64 if d > 0 else -((-d) // 64 * 64)
            size = old + d; assert size >= len(new)
            out += P[c[0]:c[0] + 4] + struct.pack("<I", size) + P[c[0] + 8:c[0] + 12]
            out += new + bytes(size - len(new))
            out += bytes(((-size) % 4))
            shifts.append((body + old, d))
            assert len(out) == nxt + delta + d, "padding mismatch"
            delta += d
        else:
            out += P[c[0]:nxt]

    def reloc(x):
        return x + sum(d for end, d in shifts if x >= end)
    vals = [struct.unpack_from("<Q", P, e)[0] for e in ents]
    new_ents = [reloc(e) for e in ents]
    for e, v in zip(new_ents, vals):
        struct.pack_into("<Q", out, e, reloc(v))
    struct.pack_into("<%dI" % len(new_ents), out, reloc(pof[0]) + 16, *new_ents)
    return bytes(out)


# ---------- geometry ----------
def convert_geometry(g, subs, with_uv1, uv=None):
    """uv(i) -> arcade (u, v) replaces UV0 when given."""
    V, N, T, C, U0, U1, I = g["V"], g["N"], g["T"], g["C"], g["U0"], g["U1"], g["I"]
    sx, sy, ox, oy = LM_SCALE_OFFSET
    used = sorted({i for s in subs for tri in I[s] for i in tri})
    remap = {old: new for new, old in enumerate(used)}
    assert len(used) < 65536
    vb = bytearray()
    for i in used:
        x, y, z = V[i][:3]
        nx, ny, nz = N[i][:3]
        tx, ty, tz, tw = T[i]
        p = (-x, -z, y); n = (-nx, -nz, ny); t = (-tx, -tz, ty); w = -tw
        bn = (n[1] * t[2] - n[2] * t[1], n[2] * t[0] - n[0] * t[2], n[0] * t[1] - n[1] * t[0])
        bn = tuple(c * w for c in bn)
        vb += struct.pack("<3f", *p) + h(n[0]) + h(n[1]) + h(n[2]) + h(0.0)
        vb += bytes((255, 255, 255, 255))
        if uv:
            vb += struct.pack("<2f", *uv(i))
        else:
            u, v = U0[i][:2]; vb += struct.pack("<2f", u, 1.0 - v)
        if with_uv1:
            u, v = U1[i][:2]; vb += struct.pack("<2f", u * sx + ox, 1.0 - (v * sy + oy))
        vb += h(t[0]) + h(t[1]) + h(t[2]) + h(w) + h(bn[0]) + h(bn[1]) + h(bn[2]) + h(0.0)
    ib = bytearray()
    for s in subs:
        for a, b, c in I[s]:
            ib += struct.pack("<3H", remap[a], remap[b], remap[c])
    pts = [(-V[i][0], -V[i][2], V[i][1]) for i in used]
    return bytes(vb), bytes(ib), len(used), len(ib) // 2, pts


def prop_part(g, k, n):
    """Part k of n of a prop group (vertex range on a 4-vertex boundary, triangles fully inside it): for groups too big
    for one slot (65535 vertices), e.g. the 156k-vertex audience quads."""
    nv = len(g["V"]); step = -(-nv // n // 4) * 4
    a, b = k * step, min(nv, (k + 1) * step)
    out = {key: g[key][a:b] for key in ("V", "N", "U0", "U1")}
    out["I"] = [[x - a, y - a, z - a] for x, y, z in g["I"] if a <= min(x, y, z) and max(x, y, z) < b]
    return out


def widen_quads(g, factor):
    """Scale every 4-vertex quad horizontally (x / z) about its centre: SIFAS penlights are 0.12 m sticks that its
    shader and bloom make glow; in the arcade they need real width to show from the stage cameras."""
    V = []
    for q in range(0, len(g["V"]), 4):
        vs = g["V"][q:q + 4]
        cx = sum(v[0] for v in vs) / len(vs); cz = sum(v[2] for v in vs) / len(vs)
        V += [[cx + (v[0] - cx) * factor, v[1], cz + (v[2] - cz) * factor] for v in vs]
    return dict(g, V=V)


def quad_colours(nverts, colours, rand_bright, seed):
    """One random colour (from colours, 0..1 RGB) x (1 +- rand_bright) per 4-vertex quad -> RGBA8 per vertex."""
    import random
    rng = random.Random(seed); out = []
    for _ in range(0, nverts, 4):
        c = rng.choice(colours); f = 1.0 + rng.uniform(-rand_bright, rand_bright)
        out += [bytes([min(255, int(255 * x * f)) for x in c] + [255])] * 4
    return out[:nverts]


def prop_geometry(groups, band=None, colours=None, double=False):
    """Merged stage-effect props (world-space Unity V / N / U0 / U1, see sifas_props.py) -> stride-48 slot geometry
    (no lightmap UV). band: LED panel -> UV = palette column (U1.x * 256) in that band, as led_uv. colours: per-vertex
    RGBA8 list (default white). double: also write every triangle reversed."""
    vb, ib, pts = bytearray(), bytearray(), []
    base = 0
    white = bytes((255, 255, 255, 255))
    for g in groups:
        for k, (v, n) in enumerate(zip(g["V"], g["N"])):
            p = (-v[0], -v[2], v[1]); nn = (-n[0], -n[2], n[1])
            vb += struct.pack("<3f", *p) + h(nn[0]) + h(nn[1]) + h(nn[2]) + h(0.0)
            vb += colours[base + k] if colours else white
            if band is None:
                u, w = g["U0"][k]; vb += struct.pack("<2f", u, 1.0 - w)
            else:
                col = min(255, int(g["U1"][k][0] * 256)); vb += struct.pack("<2f", 0.0, (band * 256 + col + 0.5) / LED_TEX_H)
            vb += h(1.0) + h(0.0) + h(0.0) + h(1.0) + h(0.0) + h(1.0) + h(0.0) + h(0.0)
            pts.append(p)
        for a, b, c in g["I"]:
            ib += struct.pack("<3H", base + a, base + b, base + c)
            if double:                    # back faces too (SIFAS penlight quads are one-sided, its shader faces them)
                ib += struct.pack("<3H", base + a, base + c, base + b)
        base += len(g["V"])
    assert base < 65536, base
    return bytes(vb), bytes(ib), base, len(ib) // 2, pts


def prop_texture(img, mode):
    img = img.convert("RGBA")
    if mode == "lum":                       # additive SIFAS texture: black = transparent for the alpha-tested slot
        r, g, b, a = img.split()
        lum = Image.merge("RGB", (r, g, b)).convert("L")
        a2 = Image.composite(lum.point(lambda v: 255 if v >= 40 else 0), Image.new("L", img.size, 0),
                             a.point(lambda v: 255 if v >= 40 else 0))
        return Image.merge("RGBA", (r, g, b, a2))
    if mode == "lumsoft":                   # additive SIFAS texture: graded alpha from brightness (soft edges where the
        r, g, b, a = img.split()            # slot blends; an alpha-tested slot cuts it at its threshold instead)
        lum = Image.merge("RGB", (r, g, b)).convert("L")
        gain = float(os.environ.get("SIFAS_SOFT_GAIN", 2.0))
        a2 = lum.point(lambda v: max(0, min(255, int((v - 8) * gain))))
        return Image.merge("RGBA", (r, g, b, a2))
    if mode == "opaque":
        return Image.merge("RGBA", img.split()[:3] + (Image.new("L", img.size, 255),))
    return img


# ---------- textures ----------
def btx_bgra(template, name, img):
    img = img.convert("RGBA"); w, hh = img.size
    r, g, b, a = img.split(); data = Image.merge("RGBA", (b, g, r, a)).tobytes()
    hdr = bytearray(template[:0x30])
    struct.pack_into("<HHI", hdr, 8, w, hh, w * 4)
    hdr[0x10] = 0x00; hdr[0x12] = 0x00                      # format 0 = BGRA8 (as card art), 1 mip level
    nm = name.encode() + b"\0"
    do = (0x30 + len(nm) + 15) // 16 * 16
    struct.pack_into("<I", hdr, 0x18, do); struct.pack_into("<I", hdr, 0x20, len(data)); struct.pack_into("<I", hdr, 0x24, 0x30)
    return bytes(hdr) + nm + bytes(do - 0x30 - len(nm)) + data


LM_GAIN = float(os.environ.get("SIFAS_LM_GAIN", 2.0))   # dLDR x2; lower = darker night (SIFAS also blends the stage
                                                        # towards black by its Ambient/MainStage amount, 0.25-0.88)


def lightmap_x2(img):
    return img.convert("RGB").point(lambda v: min(255, round(v * LM_GAIN))).convert("RGBA")


BAYER8 = [[0, 32, 8, 40, 2, 34, 10, 42], [48, 16, 56, 24, 50, 18, 58, 26], [12, 44, 4, 36, 14, 46, 6, 38],
          [60, 28, 52, 20, 62, 30, 54, 22], [3, 35, 11, 43, 1, 33, 9, 41], [51, 19, 59, 27, 49, 17, 57, 25],
          [15, 47, 7, 39, 13, 45, 5, 37], [63, 31, 55, 23, 61, 29, 53, 21]]


def bulb_mask(mask, size):
    """Which texels go to the glowing bulb layer. Bulbs (mask >= BULB_LEVEL) always; their halos (HALO_LEVEL..
    BULB_LEVEL) with an ordered dither whose density follows the mask, since the arcade glow is one flat colour per
    material while SIFAS emits colour x mask (70% of the mask is halo: without it the trees keep their grey-white)."""
    m = mask.convert("L").resize(size); src = m.load()
    out = Image.new("L", size, 0); px = out.load()
    for y in range(size[1]):
        row = BAYER8[y & 7]
        for x in range(size[0]):
            v = src[x, y]
            if v >= BULB_LEVEL or (v >= HALO_LEVEL and (v - HALO_LEVEL) * 64 > row[x & 7] * (BULB_LEVEL - HALO_LEVEL)):
                px[x, y] = 255
    return out


def bulb_split(img, mask, mode):
    """mode "bulb": only the emissive-mask bulbs + dithered halos (opaque, albedo dimmed); "nobulb": everything else."""
    img = img.convert("RGBA"); r, g, b, a = img.split()
    # SIFAS's cut-out shader clips the emission with the texture alpha too: no glowing texels where the albedo is cut out
    bulb = Image.composite(bulb_mask(mask, img.size), Image.new("L", img.size, 0), a.point(lambda v: 255 if v >= 128 else 0))
    if mode == "bulb":
        grey = Image.merge("RGB", (r, g, b)).convert("L").point(lambda v: int(v * BULB_DIM))
        return Image.merge("RGBA", (grey, grey, grey, bulb))
    return Image.merge("RGBA", (r, g, b, Image.composite(Image.new("L", img.size, 0), a, bulb)))


def led_uv(g, band):
    def uv(i):
        col = min(255, int(g["U1"][i][0] * 256))
        return 0.0, (band * 256 + col + 0.5) / LED_TEX_H
    return uv


def led_palette_texture(palettes):
    """palettes = PIL images (256 columns x R rows) in band order -> LED_TEX_W x LED_TEX_H RGBA (see LED_SLOTS)."""
    out = Image.new("RGBA", (LED_TEX_W, LED_TEX_H), (0, 0, 0, 255)); px = out.load()
    for band, pal in enumerate(palettes):
        pal = pal.convert("RGBA"); R = pal.size[1]; pp = pal.load()
        for x in range(LED_TEX_W):
            # Unity v = x / W, bottom-up: PNG row y = (1 - v) * R - 0.5, bilinear with wrap (palettes are Repeat)
            y = ((1.0 - x / LED_TEX_W) * R - 0.5) % R
            y0 = int(y); f = y - y0; y1 = (y0 + 1) % R
            for col in range(256):
                a, b = pp[col, y0], pp[col, y1]
                c = tuple(round(a[k] + (b[k] - a[k]) * f) for k in range(3)) + (255,)
                px[x, band * 256 + col] = (0, 0, 0, 255) if col == LED_OFF_COLUMN else c
    return out


def main():
    ext, st018, st090, out_path = sys.argv[1:5]
    g = json.load(open(os.path.join(ext, "ground.json")))
    def box(pts):
        lo = [min(p[k] for p in pts) for k in range(3)]; hi = [max(p[k] for p in pts) for k in range(3)]
        return lo + hi + [(lo[k] + hi[k]) / 2 for k in range(3)] + [math.dist(lo, hi) / 2]
    meshes = {}; allpts = []
    for slot, (subs, uv1) in SLOTS.items():
        vb, ib, nv, ni, pts = convert_geometry(g, subs, uv1)
        meshes[slot] = (vb, ib, nv, ni, box(pts)); allpts += pts
        print("%s: subs %s, %d vertices %d indices" % (slot, subs, nv, ni))
    mat_colours = {}
    if LED_DIR:
        for band, (slot, (mesh, _, mat)) in enumerate(LED_SLOTS.items()):
            lg = json.load(open(os.path.join(LED_DIR, "mesh", mesh + ".json")))
            vb, ib, nv, ni, pts = convert_geometry(lg, range(len(lg["I"])), False, led_uv(lg, band))
            meshes[slot] = (vb, ib, nv, ni, box(pts)); allpts += pts; mat_colours[mat] = WHITE_MATERIAL
            print("%s: %s, %d vertices %d indices" % (slot, mesh, nv, ni))
    prop_tex = {}
    if PROPS:
        pj = json.load(open(os.path.join(PROPS_DIR, "props.json")))
        for p in PROPS:
            # "part": [k, n] = k-th of n slices of the group(s) (big groups over several slots); "colours": [[r, g, b]
            # 0..1, ...] + "rand_bright" = one random colour per quad as vertex colour (audience penlights)
            groups = [pj[n] if "part" not in p else prop_part(pj[n], *p["part"]) for n in p["groups"]]
            if "widen" in p:
                groups = [widen_quads(g, p["widen"]) for g in groups]
            if "scale" in p:     # uniform scale about the origin: SIFAS draws its sky domes behind everything (queue
                # order, no depth), the arcade depth-tests them, so a 40 m dome hides the 40-112 m audience; a bigger
                # dome looks the same from the stage cameras
                groups = [dict(g, V=[[c * p["scale"] for c in v] for v in g["V"]]) for g in groups]
            cols = None
            if "colours" in p:
                cols = quad_colours(sum(len(g["V"]) for g in groups), p["colours"], p.get("rand_bright", 0.0),
                                    p["slot"])
            vb, ib, nv, ni, pts = prop_geometry(groups, p.get("led_band"), cols, p.get("double_sided", False))
            meshes[p["slot"]] = (vb, ib, nv, ni, box(pts)); allpts += pts
            mat_colours[p.get("material", p["slot"])] = WHITE_MATERIAL
            print("%s: props %s, %d vertices %d indices" % (p["slot"], p["groups"], nv, ni))
            if p["img"] == "led":
                pals = [Image.open(os.path.join(PROPS_DIR, "tex", n + ".png")) for n in LED_PALETTES]
                prop_tex[p["btx"]] = led_palette_texture(pals)
            else:
                prop_tex[p["btx"]] = prop_texture(Image.open(os.path.join(PROPS_DIR, "tex", p["img"] + ".png")),
                                                  p.get("alpha", "keep"))
                if "tint" in p:       # "tint": [r, g, b] 0..1 baked into the slot texture (the slot shaders ignore
                    ch = prop_tex[p["btx"]].split()   # vertex colours, so per-slot colour is the only option)
                    prop_tex[p["btx"]] = Image.merge("RGBA", [c.point(lambda v, f=f: min(255, round(v * f)))
                                                              for c, f in zip(ch[:3], p["tint"])] + [ch[3]])
    bounds = box(allpts)
    print("bounds", [round(x, 1) for x in bounds])

    s18 = open(st018, "rb").read(); s90 = open(st090, "rb").read()
    top18 = {n: (p, sz) for n, p, sz in recs(s18)}
    top90 = recs(s90); names90 = [n for n, p, sz in top90]
    # model.pac -> mdl BMAR -> BML part
    mp, ms = top18["model.pac"]; model_arc = s18[mp:mp + ms]
    (mname, bp, bs), = recs(model_arc)
    bmar = model_arc[bp:bp + bs]; inner = bmar[8:]
    parts = recs(inner)
    bml_i = [i for i, (n, p, sz) in enumerate(parts) if inner[p:p + 4] == b"BML\0"][0]
    _, pp, ps = parts[bml_i]
    # flower_001..003 hang under node flower_set, offset (-15.34, 5.58, 1.61): reset it or the LEDs move 15 m sideways
    reset = LED_PARENTS if LED_DIR else ()
    if PROPS:     # prop slots sit under various st018 group nodes with their own offsets: make every node identity
        reset = "ALL"   # except the axis node (Z-up -> Y-up); all non-replaced meshes are hidden anyway
    new_bml = edit_bml(inner[pp:pp + ps], meshes, bounds, mat_colours, reset_nodes=reset)
    a_in = find_align(inner); a_model = find_align(model_arc)
    new_model = arc_rebuild(model_arc, {0: bmar[:8] + arc_rebuild(inner, {bml_i: new_bml}, a_in)}, a_model)

    tp, ts = top18["texture.pac"]; tex_arc = s18[tp:tp + ts]
    a_tex = find_align(tex_arc); rep = {}
    for i, (n, p, sz) in enumerate(recs(tex_arc)):
        if n in TEX:
            src, mode = TEX[n] if isinstance(TEX[n], tuple) else (TEX[n], None)
            img = Image.open(os.path.join(ext, src + ".png"))
            if src.endswith("_lm"):
                img = lightmap_x2(img)
            if mode:
                img = bulb_split(img, Image.open(os.path.join(ext, EMI_MASK + ".png")), mode)
            if n in TEX_MUL:              # layout "tex_mul": {btx: [r, g, b]} fixed colour multiply (e.g. night floor)
                rgba = img.convert("RGBA"); ch = rgba.split()
                img = Image.merge("RGBA", [c.point(lambda v, f=f: min(255, round(v * f))) for c, f in
                                           zip(ch[:3], TEX_MUL[n])] + [ch[3]])
            rep[i] = btx_bgra(tex_arc[p:p + 0x30], n[:-4], img)
        elif LED_DIR and n in LED_TEX:
            pals = [Image.open(os.path.join(LED_DIR, "tex", pal + ".png")) for _, pal, _ in LED_SLOTS.values()]
            rep[i] = btx_bgra(tex_arc[p:p + 0x30], n[:-4], led_palette_texture(pals))
        elif n in prop_tex:
            rep[i] = btx_bgra(tex_arc[p:p + 0x30], n[:-4], prop_tex[n])
    missing = set(prop_tex) - {n for n, p, sz in recs(tex_arc)}
    assert not missing, ("textures not in st018 texture.pac", missing, [n for n, p, sz in recs(tex_arc)])
    assert len(rep) == len(TEX) + (len(LED_TEX) if LED_DIR else 0) + len(prop_tex), rep.keys()
    if os.environ.get("KEEP_TEXTURES"):                     # diagnostic: SIFAS geometry with st018's own textures
        rep = {}
    new_tex = arc_rebuild(tex_arc, rep, a_tex)

    a_top = find_align(s90)
    out = arc_rebuild(s90, {names90.index("model.pac"): new_model, names90.index("texture.pac"): new_tex}, a_top)
    open(out_path, "wb").write(out)
    print("wrote", out_path, len(out), "bytes; aligns top %#x model %#x bmar %#x tex %#x" % (a_top, a_model, a_in, a_tex))


if __name__ == "__main__":
    main()
