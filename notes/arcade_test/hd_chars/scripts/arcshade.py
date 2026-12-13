"""Arcade costume shading data for the ArcMember shader (ArcShade.cs, switch "arcShading" / -arcshading 1).

Per outfit folder (written next to the .arch; players without ArcShade never open these files):
  arcshade.json  one record per .arch mesh, same order: the ll3model pass of its .mad material (8 feature digits, mad state
                 m8 / mC / v10 / +0x1c..0x1f / type +0x28), the pass params (vSpecularParamFs, gEmissionColor, gRimLightColor,
                 gRimLightParameter, gTestParameter, gEnvironmentColor), the BML MATE modifier colour (vModifierColor), and the
                 png names of the pass textures (tSssTexture, tSpecularMap, tLightMap, tNormalMap, tMaskMap, tEnvMap,
                 tCellLookAt). "" = slot empty.
  arcshade.bin   "ASB1" i32 nMesh; per mesh: i32 nTan, nTan*4 f32 (Unity tangent xyz + handedness w so that binormal =
                 cross(n, t) * w), only where the pass has a normal map, else 0. No uv1: every ll3model vertex program
                 (000 / 001 / 010 / 011, all keys without the morph-texture bits 0x400 / 0x800) writes TEXCOORD4.zw = .xy =
                 uv0, so the lightmap (t6 at v3.zw) samples uv0 (notes/arcade_shading/shaders/ll3model-000_*.asm).
                 Then "FUR1" i32 nMesh; per mesh: i32 nH, nH f32 = the fur shell height h (TEXCOORD2.x) per vertex for
                 fur_simple meshes, else 0.
  fur_simple     meshes whose material has no ll3model pass but the fur_simple-0 / fur_simple-1xxxx passes (ArcFur shader):
                 record "fur" = pixel program digits (10000, 10001 + sdw, 10101 + sdw + toon cell), furp = vFurParameter,
                 fsfur = vFsFurParamter, spec = vSpecularParamFs, fmap = tFurMap0 png, fadr = its texture record bytes
                 0x1c..0x1d (00 00 on the fur map, 01 01 on every model texture), sdw / cell as for ll3model.
  textures       pass textures not there yet: decoded from the outfit pack / character pack / shader/common_shader_tex.pac.
                 Character and common textures go to ArcadeOutfits/_shared (same lookup as ArcHd.TexFile) unless a different
                 image of that name is there already, then into the outfit folder.
Stage lights: arcshade.py lights <ArcadeOutfits dir> <inventory.csv>  -> <dir>/arcshade_lights.json (see lights()).

Modes:
  hd_export.py calls write() for every new export (same mesh list as the .arch).
  arcshade.py outfit <outfit folder> [arcade char id] [series]: for an existing folder c<member>_d<series> (re-export the
  shading data only; the .arch is read to check the mesh order).
Run (host venv): see notes/arcade_shading/README.md."""
import io
import json
import os
import re
import struct
import sys

sys.path[:0] = ["/o/work/deps", "/t", "/o/scripts"]
import numpy as np  # noqa: E402

from bmar_dump import chunks, layout, parse  # noqa: E402
from pac_list import parse_arc, unpack_cmp  # noqa: E402

G = "/g"
SLOTS = {"tSssTexture": "sdw", "tSpecularMap": "spe", "tLightMap": "lgt", "tNormalMap": "nrm", "tMaskMap": "msk",
         "tEnvMap": "env", "tCellLookAt": "cell"}
PRMS = {"vSpecularParamFs": "spec", "gEmissionColor": "emis", "gRimLightColor": "rimc", "gRimLightParameter": "rimp",
        "gTestParameter": "test", "gEnvironmentColor": "envc"}
M = np.array([[-1.0, 0, 0], [0, 0, 1], [0, -1, 0]])   # arcade model space -> Unity (hd_export.py)


def dropped(mesh_name, mat_name):
    """the meshes hd_export.py leaves out of the .arch: unified_mesh (one vertex, no triangle to draw). The *_ef meshes
    (materials named by dress_data s_offscreen_ef_data) are kept: ll3 draws them in the colour pass like any mesh (traced
    live, notes/arcade_coverage/night_e: 2e72a0 -> 342f00 every frame for c21/c22 d260 outer_ef), with their own texture
    unless the offscreen effect loads and puts its render target into texture slot 0 (11f300; effects 251..253 of
    d360 / d160 / d260 are not in ef.pac, so those keep their white _ef texture over the coloured outer layer)."""
    return mesh_name == "unified_mesh" or mat_name == "UnifiedMeshMat"


VARIANT = 1   # Character+0x754c: 1 for every member in the viewer (hooked, notes/arcade_decomp/hook/grptrace_1450001.log)


def hidden_nodes(b_mdl, model, series):
    """BMD group 8000 nodes the exe hides at load (bc030, coverage item 15), with their subtrees (d4250 recurses):
    d127 (dress 0x7f, the back wings) always; d132 (0x84, the glasses) when Character+0x754c == 1. +0x754c is the create
    param byte +0x30 = the member card's variant (member_card_datas.bin record +0x08: 1 basic, 2 the Finale Focus card),
    but the viewer passes 1 for every card (hook above), so the reference videos never show the glasses. Group table in the
    BMD (mad): u16 count at +0x0c, offset at +0x20, entries {u16 id, u16 n, u32 offset of n u16 node indices}."""
    dress = int(series[1:])
    if dress not in (127, 132) or (dress == 132 and VARIANT != 1):
        return set()
    mad = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}["BMD"]
    assert mad[:4] == b"mad\0", mad[:4]
    ng, og = struct.unpack_from("<H", mad, 0xc)[0], struct.unpack_from("<I", mad, 0x20)[0]
    out = set()
    for g in range(ng):
        gid, n, off = struct.unpack_from("<HHI", mad, og + 8 * g)
        if gid == 8000:
            out.update(struct.unpack_from("<%dH" % n, mad, off))
    assert out, ("no group 8000 in", series)
    for i, nd in enumerate(model["nodes"]):   # nodes are stored parents first
        if nd["parent"] in out:
            out.add(i)
    return out


def walk(b, path=""):
    """(path, bytes) of every entry of a (nested, maybe compressed) ARC archive"""
    if b[:4] == b"cmp\0":
        b = unpack_cmp(b)
    if b[:4] != b"ARC\0":
        return
    for _t, n, o, s, _h in parse_arc(b):
        d = b[o:o + s]
        if d[:4] == b"cmp\0":
            d = unpack_cmp(d)
        yield path + "/" + n, d
        if d[:4] == b"ARC\0":
            yield from walk(d, path + "/" + n)


def btx_index(paths):
    out = {}
    for p in paths:
        for q, d in walk(open(p, "rb").read()):
            if d[:4] == b"btx\0":
                out.setdefault(re.sub(r"\.(btx|tga)$", "", q.split("/")[-1], flags=re.I), (p, d))
    return out


def parse_mad(d):
    """the .mad material list (notes/arcade_coverage/render/scripts/madlib.py) plus each material's 0x60-byte record"""
    def cs(o):
        return d[o:d.index(b"\0", o)].decode("latin1") if 0 < o < len(d) else None
    nm = struct.unpack_from("<H", d, 0xa)[0]
    o_mat = struct.unpack_from("<I", d, 0x18)[0]
    ntx, npass = struct.unpack_from("<HH", d, 0x28)
    nprm, o_tx, o_pass, o_prm = struct.unpack_from("<IIII", d, 0x2c)
    tex = []
    for i in range(ntx):
        r = d[o_tx + 0x30 * i: o_tx + 0x30 * (i + 1)]
        tex.append((cs(struct.unpack_from("<I", r, 0xc)[0]), cs(struct.unpack_from("<I", r, 4)[0]), r[0x1c:0x1e].hex()))
    passes = []
    for i in range(npass):
        r = d[o_pass + 0x30 * i: o_pass + 0x30 * (i + 1)]
        p0, t0 = struct.unpack_from("<HH", r, 0x10)
        passes.append((cs(struct.unpack_from("<I", r, 4)[0]), p0, t0, r[0x15], r[0x16]))
    prm = []
    for i in range(nprm):
        r = d[o_prm + 0x20 * i: o_prm + 0x20 * (i + 1)]
        prm.append((cs(struct.unpack_from("<I", r, 0)[0]), struct.unpack_from("<4f", r, 0x10)))
    mats = {}
    for i in range(nm):
        r = d[o_mat + 0x60 * i: o_mat + 0x60 * (i + 1)]
        p0, pn = struct.unpack_from("<HH", r, 0x24)
        m8, mc, v10 = struct.unpack_from("<III", r, 8)
        m = dict(m8=m8, mC=mc, v10=v10, b1c=r[0x1c:0x20].hex(), type=r[0x28], passes=[])
        for k in range(p0, p0 + pn):
            sh, pp0, tt0, npr, ntex = passes[k]
            m["passes"].append(dict(sh=sh, tex=tex[tt0:tt0 + ntex] if tt0 != 0xffff else [],
                                    prm=prm[pp0:pp0 + npr] if pp0 != 0xffff else []))
        mats[cs(struct.unpack_from("<I", r, 4)[0])] = m
    return mats


def mate_records(b_mdl):
    bml = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}["BML"]
    return [body for tag, body in chunks(bml) if tag == "MATE"]


def find_mad(opac, b_mdl):
    parts = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}
    for k, v in parts.items():
        if v[:4] == b"mad\0":
            return v
    mads = [d for _p, d in walk(open(opac, "rb").read()) if d[:4] == b"mad\0"]
    assert len(mads) == 1, ("mad files in", opac, len(mads))
    return mads[0]


# PS texture registers of the ll3model / fur_simple pixel programs: the same register per texture name in every dumped
# program (notes/arcade_coverage/render/shaders/*_10.asm, 19 ll3model + 2 fur_simple) [data]
REG_LL3 = {"tColorMap0": 0, "tSssTexture": 1, "tSpecularMap": 2, "tNormalMap": 3, "tMaskMap": 4, "tEnvMap": 5,
           "tLightMap": 6, "tCellLookAt": 8}
REG_FUR = {"tColorMap0": 0, "tFurMap0": 1, "tSssTexture": 3, "tCellLookAt": 8}


def ll3_used(dg):
    """the pass texture slots an ll3model pixel program samples (its digits; tColorMap0, set every draw, left out)"""
    return {"tSssTexture": dg[7] == "1", "tSpecularMap": dg[0] == "1", "tLightMap": dg[2] in "12",
            "tNormalMap": dg[1] == "1", "tMaskMap": dg[6] == "1", "tEnvMap": dg[4] == "1", "tCellLookAt": dg[3] == "1"}


def reg_state(cc, opac, mad, draws, btx=None):
    """What the arcade binds for each texture slot of each draw (notes/arcade_shading/missing_tex/NOTES.md).
    A pass texture is bound only when TextureDb finds its name (2fa630 -> 30fa70; the textures of the outfit pack, the
    character pack and common_shader_tex; another character's texture of the same series is found when that member is in
    the lineup in that series and loaded first: a lower character id). A missing name, or a texture record without a name (Aqours d116 topsB / tops_fur tLightMap), leaves the
    slot's handle -1: the sampler commit 393dd0 then sets no SRV [exe], and the register keeps the SRV of the draw before
    [trace, hook/arcmiss.cpp]. The draws of one member's model in one pass are consecutive (opaque pass: material type 0 / 1
    in BMD draw-list order; blended pass: type 2) [trace], so the draw before is the model's previous draw of that pass.
    draws: (mesh name, material name) of every drawn node in BMD draw-list order (hidden nodes left out).
    Returns per draw None (no ll3model / fur_simple pass) or dict(sh, type, slots={slot: (reg, how, name, got)}):
    how "found" / "other" (another member's pack of the same series, lineup-dependent) / "missing" / "noname" (a record
    without a name) / "norec" (the program samples the slot, the pass has no record for it);
    got: the texture the register holds (= name when found / other; else the earlier draw's; None when nothing of this
    model set it: it comes from the member drawn before, so from the lineup)."""
    series = os.path.basename(opac)[:-4]
    if btx is None:
        btx = btx_index([opac, f"{G}/chr/{cc}/{cc}.pac", f"{G}/shader/common_shader_tex.pac"])
    low = {k.lower() for k in btx}
    other = {}

    def how(name):
        if not name:
            return "noname"
        n = re.sub(r"\.tga$", "", name, flags=re.I).lower()
        if n in low:
            return "found"
        mm = re.match(r"(?:c|mod_)(\d+)_", n)
        oc = "c%02d" % int(mm.group(1)) if mm else cc
        # the members load in character id order (c11 c12 .. c19 c21 c22, c01 .. c09, whatever the slots) and a material
        # looks its textures up when its member loads: c21 Sarah d200's c22_leah_..._legs_ref -1, then found for Leah
        # herself [trace, hook/truth a1 / aqours / m1 NAME order]. So only a member of a lower id lends a texture.
        if oc != cc and int(oc[1:]) < int(cc[1:]):
            if oc not in other:
                p = f"{G}/chr/{oc}/{series}/{series}.pac"
                other[oc] = {k.lower() for k in btx_index([p])} if os.path.exists(p) else set()
            if n in other[oc]:
                return "other"
        return "missing"

    mlow = {k.lower(): v for k, v in mad.items() if k}
    # pass -> {register: texture name} at the model's first draw of the pass [trace, hook/truth m1b / m2b]: t8 holds the
    # cell.tga SRV at every colour-pass draw of every member. Every other register holds what the member drawn before left
    # there (the blended pass of the first member: empty, a null SRV), which depends on the lineup: None
    state = {"opaque": {8: "cell"}, "blend": {8: "cell"}}
    out = []
    for _mesh, mat in draws:
        mt = mad.get(mat) or mlow.get(mat.lower())
        if mt is None:
            out.append(None)
            continue
        ps = [p for p in mt["passes"] if p["sh"] and re.match(r"ll3model-\d{8}$", p["sh"])]
        fp = [p for p in mt["passes"] if p["sh"] and re.match(r"fur_simple-1[01]{4}$", p["sh"])]
        if ps:
            p, dg = ps[0], ps[0]["sh"].split("-")[1]
            regs, used = REG_LL3, ll3_used(dg)
        elif fp:
            p, dg = fp[0], fp[0]["sh"].split("-")[1]
            regs = REG_FUR
            used = {"tFurMap0": True, "tSssTexture": dg[4] == "1", "tCellLookAt": dg[2] == "1"}
        else:
            out.append(None)
            continue
        ps_key = "blend" if mt["type"] == 2 else "opaque"
        st = state.setdefault(ps_key, {})
        names = {s: t for s, t, _a in p["tex"]}
        slots = {}
        for s, reg in regs.items():
            if not used.get(s):
                continue
            t = names.get(s)
            h = how(t) if s in names else "norec"
            if h in ("found", "other"):
                got = re.sub(r"\.tga$", "", t, flags=re.I)
            else:
                got = st.get(reg)
            slots[s] = (reg, h, t, got)
        for s, (reg, h, t, got) in slots.items():
            if got is not None:
                st[reg] = got
        out.append(dict(sh=p["sh"], type=mt["type"], slots=slots))
    return out


def same_pixels(path, img):
    from PIL import Image
    with Image.open(path) as a:
        return a.size == img.size and np.array_equal(np.asarray(a.convert("RGBA")), np.asarray(img.convert("RGBA")))


def write(dest, cc, opac, model, b_mdl, kept, log=print, use_shared=True, stem="arcshade"):
    """kept: (mesh index, material index) of every .arch mesh, in .arch order. use_shared False (hd_export.py, a stage folder
    that is moved into ArcadeOutfits on its own): every texture into dest. stem: the data file names <stem>.json / .bin
    (a song's hd folder holds several .arch files: "<arch name>.arcshade", ArcShade.Apply looks for that first)."""
    from tex2png import decode
    dest = os.path.normpath(dest)
    mad = parse_mad(find_mad(opac, b_mdl))
    mlow = {k.lower(): v for k, v in mad.items() if k}
    mates = mate_records(b_mdl)
    # BML MESH byte +0x5e per mesh (model["meshes"] is in MESH chunk order, hd_export.py mesh_pal): FUN_140321c10 / 321d60 set the
    # runtime mesh +0x18 = (byte == 0), the cull index FUN_140343990 hands RenderDev slot 0x68 for the colour pass (0 NONE, 1 BACK)
    # [exe, notes/overnight/outol_tools/mesh5e.py]; the outol hook on 90001 saw D3D cull NONE on every outlined member mesh whose
    # byte is set [trace]. Written as "dbl" (1: drawn double-sided); ArcShade.cs sets _Cull Off for it.
    _bml = {t: b_mdl[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b_mdl[8:])}["BML"]
    mcull = [body[0x5e] for tag, body in chunks(_bml) if tag == "MESH"]
    assert len(mcull) == len(model["meshes"]), (len(mcull), len(model["meshes"]))
    assert len(mates) == len(model["materials"]), (len(mates), len(model["materials"]))
    btx = None
    shared = os.path.join(os.path.dirname(dest), "_shared")
    recs, blob, made = [], [b"ASB1", struct.pack("<i", len(kept))], []
    furh = []   # per mesh: the fur shell height h (TEXCOORD2.x) of every vertex, or None
    series = os.path.basename(opac)[:-4]
    # what the arcade binds per slot (reg_state), for the kept meshes: the drawn nodes minus the dropped ones
    hid = hidden_nodes(b_mdl, model, series)
    drawn = [(mi, ma) for node, mi, ma in model["draws"] if node not in hid]
    rs = reg_state(cc, opac, mad, [(model["meshes"][mi]["name"], model["materials"][ma][0]) for mi, ma in drawn])
    keep = [not dropped(model["meshes"][mi]["name"], model["materials"][ma][0]) for mi, ma in drawn]
    rs = [r for r, k in zip(rs, keep) if k]
    if [d for d, k in zip(drawn, keep) if k] != [tuple(x) for x in kept]:
        log("  arcshade: the kept meshes are not the drawn ones in draw order: missing textures stay off (no register state)")
        rs = [None] * len(kept)

    def png(name, need):
        """png file name of a pass texture, written if no file of that name is there yet"""
        nonlocal btx
        if not name:
            return ""
        name = re.sub(r"\.tga$", "", name, flags=re.I)
        fn = name + ".png"
        if not need or os.path.exists(os.path.join(dest, fn)):
            return fn   # the outfit's own file (ArcHd.TexFile looks there first); a _shared file is checked against the pack below
        if btx is None:
            btx = btx_index([opac, f"{G}/chr/{cc}/{cc}.pac", f"{G}/shader/common_shader_tex.pac"])
        hit = btx.get(name)
        if hit is None:
            low = {k.lower(): k for k in btx}
            alt = low.get(name.lower())
            hit = btx.get(alt) if alt else None
        if hit is None:
            # a .mad naming a texture of another member's outfit of this series (c03 d027 -> c04_Umi_d027_...): the same
            # name in the packs of the character the name points at (c<NN>_ / mod_<NN>_ prefix), this series first
            mm = re.match(r"(?:c|mod_)(\d+)_", name, re.I)
            oc = "c%02d" % int(mm.group(1)) if mm else cc
            import glob
            same = f"{G}/chr/{oc}/{series}/{series}.pac"
            for p in [same] * os.path.exists(same) + sorted(glob.glob(f"{G}/chr/{oc}/d*/d*.pac")):
                if p == opac:
                    continue
                more = btx_index([p])
                k = name if name in more else {x.lower(): x for x in more}.get(name.lower())
                if k:
                    hit = more[k]
                    log(f"  arcshade: texture {name} taken from {p.split('/chr/')[-1]}")
                    break
        if hit is None:
            log("  arcshade: missing texture " + name + " (in no pack of " + oc + "): that feature is off for the mesh")
            return ""
        _src, d = hit
        img = decode(d)
        bio = io.BytesIO()
        img.save(bio, format="png")
        data = bio.getvalue()
        out = os.path.join(dest, fn)
        # once in _shared (the outfit packs carry the same body / cell textures) unless another image of that name is there
        sp = os.path.join(shared, fn)
        if use_shared:
            # exclusive create (a hard link of a finished temp file), so parallel runs never overwrite or half-read a file
            os.makedirs(shared, exist_ok=True)
            tmp = os.path.join(dest, fn + ".tmp%d" % os.getpid())
            open(tmp, "wb").write(data)
            try:
                os.link(tmp, sp)
                os.remove(tmp)
                made.append(sp)
                return fn
            except FileExistsError:
                os.remove(tmp)
            if same_pixels(sp, img):   # the same image (szpack.py may have re-encoded the png)
                return fn
            log("  arcshade: " + fn + " differs from _shared/" + fn + ", written into the outfit folder")
        open(out, "wb").write(data)
        made.append(out)
        return fn

    for (mesh_i, mat_i), rsk in zip(kept, rs):
        m = model["meshes"][mesh_i]
        mname = model["materials"][mat_i][0]
        mt = mad.get(mname) or mlow.get(mname.lower())
        mate = mates[mat_i]
        rec = dict(name=m["name"], mat=mname, sh="", m8=0, mC=0, v10=0, b1c="", type=0,
                   mod=[round(x / 255.0, 6) for x in mate[0x18:0x1c]], memis=mate[0x10:0x14].hex())
        for k in PRMS.values():
            rec[k] = [0.0, 0.0, 0.0, 0.0]
        for k in SLOTS.values():
            rec[k] = ""
        rec.update(fur="", furp=[0.0] * 4, fsfur=[0.0] * 4, fmap="", fadr="")
        rec["dbl"] = 1 if mcull[mesh_i] else 0
        tan = None
        h = None
        if mt is None:
            log(f"  arcshade: {m['name']}: material {mname} not in the .mad, old material kept")
        else:
            rec.update(m8=mt["m8"], mC=mt["mC"], v10=mt["v10"], b1c=mt["b1c"], type=mt["type"])
            ps = [p for p in mt["passes"] if p["sh"] and re.match(r"ll3model-\d{8}$", p["sh"])]
            fv = [p for p in mt["passes"] if p["sh"] == "fur_simple-0"]
            fp = [p for p in mt["passes"] if p["sh"] and re.match(r"fur_simple-1[01]{4}$", p["sh"])]
            if not ps and fv and fp and m["extra4"] >= 1:
                # fur_simple (vertex program 0, pixel 10000 / 10001 / 10101): the shells are in the mesh, h = TEXCOORD2.x =
                # the first f32 of the extra4 block at the end of the vertex (notes/arcade_shading/tools/fur_probe.py)
                dg = fp[0]["sh"].split("-")[1]
                rec["fur"] = dg
                for n, v in fv[0]["prm"]:
                    if n == "vFurParameter":
                        rec["furp"] = [round(float(x), 6) for x in v]
                for n, v in fp[0]["prm"]:
                    if n == "vFsFurParamter":
                        rec["fsfur"] = [round(float(x), 6) for x in v]
                    elif n == "vSpecularParamFs":
                        rec["spec"] = [round(float(x), 6) for x in v]
                for slot, t, adr in fp[0]["tex"]:
                    if slot == "tFurMap0":
                        rec["fmap"], rec["fadr"] = png(t, True), adr
                    elif slot == "tSssTexture" and dg[4] == "1":
                        rec["sdw"] = png(t, True)
                    elif slot == "tCellLookAt" and dg[2] == "1":
                        rec["cell"] = png(t, True)
                o = m["stride"] - 4 * m["extra4"]
                vb = np.frombuffer(m["vb"], np.uint8).reshape(m["nvtx"], m["stride"])
                h = vb[:, o:o + 4].copy().view("<f4")[:, 0]
                if not rec["fmap"]:
                    log(f"  arcshade: {m['name']}: fur map missing, old material kept")
                    rec["fur"], h = "", None
            elif not ps:
                log(f"  arcshade: {m['name']}: {mname} has no ll3model pass ({[p['sh'] for p in mt['passes']]}), old material kept")
            else:
                p = ps[0]
                rec["sh"] = p["sh"].split("-")[1]
                dg = rec["sh"]
                use = {"sdw": dg[7] == "1", "spe": dg[0] == "1", "lgt": dg[2] in "12", "nrm": dg[1] == "1",
                       "msk": dg[6] == "1", "env": dg[4] == "1", "cell": dg[3] == "1"}
                unfound = {s for s, v in (rsk["slots"].items() if rsk else ()) if v[1] not in ("found", "other")}
                for slot, t, _adr in p["tex"]:
                    if slot in SLOTS and slot not in unfound:
                        rec[SLOTS[slot]] = png(t, use[SLOTS[slot]]) if use[SLOTS[slot]] else ""
                # a slot whose texture the arcade does not find binds nothing: the register keeps the texture of the draw
                # before (reg_state); left by the member drawn before (the lineup's): feature off
                for slot, (reg, hw, t, got) in (rsk["slots"].items() if rsk else ()):
                    if slot not in SLOTS or hw in ("found", "other"):
                        continue
                    k = SLOTS[slot]
                    what = f"{slot} {t or '(no name)'} ({hw})"
                    if got is None:
                        rec[k] = ""
                        log(f"  arcshade: {m['name']}: {what}: t{reg} holds what the member drawn before left, feature off")
                    else:
                        rec[k] = png(got, True)
                        log(f"  arcshade: {m['name']}: {what}: t{reg} keeps {got} of the draw before")
                for n, v in p["prm"]:
                    if n in PRMS:
                        rec[PRMS[n]] = [round(float(x), 6) for x in v]
                lay = layout(m["fmt"], m["extra4"])
                vb = np.frombuffer(m["vb"], np.uint8).reshape(m["nvtx"], m["stride"])

                def att(name, n):
                    o = lay[name]
                    enc = lay[name + "_enc"]
                    dt = np.float32 if enc.startswith("f32") else np.float16
                    return vb[:, o:o + n * np.dtype(dt).itemsize].copy().view(dt).astype(np.float64)
                if dg[1] == "1":
                    if "tangent" in lay and "binormal" in lay and "normal" in lay:
                        t = att("tangent", 3) @ M.T
                        b = att("binormal", 3) @ M.T
                        n = att("normal", 3) @ M.T
                        w = np.where((np.cross(n, t) * b).sum(1) < 0, -1.0, 1.0)
                        tan = np.c_[t / np.maximum(np.linalg.norm(t, axis=1, keepdims=True), 1e-12), w]
                    else:
                        log(f"  arcshade: {m['name']}: normal-map pass without tangents, normal map off")
                        rec["nrm"] = ""
        recs.append(rec)
        if tan is None:
            blob.append(struct.pack("<i", 0))
        else:
            blob.append(struct.pack("<i", len(tan)))
            blob.append(tan.astype("<f4").tobytes())
        furh.append(h)
    # "FUR1" i32 nMesh; per mesh i32 nH, nH f32 (h per vertex, .arch vertex order) for fur meshes, else 0. After the tangents:
    # players before it stop reading at the end of the tangents.
    blob += [b"FUR1", struct.pack("<i", len(kept))]
    for h in furh:
        blob.append(struct.pack("<i", 0 if h is None else len(h)))
        if h is not None:
            blob.append(h.astype("<f4").tobytes())
    with open(os.path.join(dest, stem + ".json"), "w", encoding="utf-8") as f:
        f.write('{"v": 1, "meshes": [\n' + ",\n".join(json.dumps(r) for r in recs) + "\n]}\n")
    with open(os.path.join(dest, stem + ".bin"), "wb") as f:
        f.write(b"".join(blob))
    n_sh = sum(1 for r in recs if r["sh"])
    n_fur = sum(1 for r in recs if r["fur"])
    log(f"  arcshade: {n_sh} of {len(recs)} meshes with an ll3model pass, {n_fur} fur_simple, {len(made)} textures written "
        f"({', '.join(os.path.basename(x) for x in made)})")
    return recs


def arch_mesh_names(path):
    """mesh names of an .arch (ArcHd.ReadMesh layout, hd_export.py), to check the record order"""
    b = open(path, "rb").read()
    if b[:4] == b"SZPK":   # packed (tools/arcade/szpack.py): .arch files use filter 0 = one raw deflate stream after the header
        import zlib
        _ver, raw, filt = struct.unpack_from("<iqi", b, 4)
        assert filt == 0, (path, "szpack filter", filt)
        b = zlib.decompress(b[20:], -15)
        assert len(b) == raw, path
    assert b[:4] == b"ARCH", path
    ver, = struct.unpack_from("<i", b, 4)
    p = 8

    def i32():
        nonlocal p
        v = struct.unpack_from("<i", b, p)[0]
        p += 4
        return v

    def s():
        nonlocal p
        n = b[p]
        v = b[p + 1:p + 1 + n].decode("ascii")
        p += 1 + n
        return v
    for _ in range(i32()):
        s()
        p += 4 + 40
    for _ in range(i32()):
        s()
    names = []
    for _ in range(i32()):
        names.append(s())
        col, sdw, node, nv, nidx = struct.unpack_from("<5i", b, p)
        p += 20 + (4 if ver >= 2 else 0)
        p += nv * 32 + nidx * 4
        if ver >= 2:
            for _k in range(i32()):
                s()
                p += nv * 24
        if node < 0:
            nb = i32()
            p += nb * 4 + nb * 64 + nv * 32
    return names


def outfit(dest, arc=None, series=None, arch=None):
    """arch: one .arch of a song's hd folder (Arcade/<live>/hd/c104_d260.arch, several per folder): the data goes to
    <arch name>.arcshade.json / .bin and every texture into that folder (no _shared lookup there); arc must be given."""
    base = arch[:-5] if arch else os.path.basename(os.path.normpath(dest))
    mm = re.match(r"c(\d+)_(d\d+)$", base)
    member = int(mm.group(1))
    arc = int(arc) if arc else (member if member < 100 else member - 90)
    series = series or mm.group(2)
    cc = "c%02d" % arc
    opac = f"{G}/chr/{cc}/{series}/{series}.pac"
    b_mdl = None
    for _p, d in walk(open(opac, "rb").read()):
        if d[:8] == b"BMAR104\0":
            assert b_mdl is None, "two models in " + opac
            b_mdl = d
    model = parse(b_mdl)
    kept = []
    hid = hidden_nodes(b_mdl, model, series)
    for node, mesh_i, mat_i in model["draws"]:
        if node not in hid and not dropped(model["meshes"][mesh_i]["name"], model["materials"][mat_i][0]):
            kept.append((mesh_i, mat_i))
    names = arch_mesh_names(os.path.join(dest, base + ".arch"))
    got = [model["meshes"][i]["name"] for i, _ in kept]
    assert names == got, ("mesh order differs from the .arch", names, got)
    print(base, cc, series)
    if arch:
        write(dest, cc, opac, model, b_mdl, kept, use_shared=False, stem=base + ".arcshade")
    else:
        write(dest, cc, opac, model, b_mdl, kept)


def lights(dest, inventory):
    """<ArcadeOutfits>/arcshade_lights.json: per stage the character lights (light_data.lgt records of group 2, the mask
    FUN_14011e0f0(..., 2) - light mask unverified (H1)) at dimmer g = 1 (GfxScene+0x144 at scene start): the ambient colour
    and up to 3 directional lights (Unity world direction the light travels + colour), and per song (SIFAS live id and
    arcade music id) the stage the inventory names. Songs whose stage is picked by the player (inventory stage 0) get
    "default": the group-2 rig most stages share (counted below)."""
    stages = {}
    for f in sorted(os.listdir(f"{G}/stage")):
        if not re.match(r"st\d+\.pac$", f):
            continue
        st = f[:-4]
        for q, d in walk(open(f"{G}/stage/{f}", "rb").read()):
            if not q.endswith("light_data.lgt"):
                continue
            off = size = None
            p = 0x0C
            while d[p:p + 4] == b"SYM\0":
                _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", d, p + 4)
                p += 36
                if d[noff:d.index(b"\0", noff)] == b"s_light_datas":
                    off, size = doff, dsz
            amb, dirs, md = None, [], None
            for k in range(size // 52):
                e = d[off + 52 * k: off + 52 * k + 52]
                grp, ty = struct.unpack_from("<II", e, 0)
                if ty == 0 and md is None:
                    # gMeshDir light (FUN_1400d26f0 -> FUN_14011d570): the scene's FIRST directional light, any group
                    # (FUN_14025f570 appends records in file order; tools/lgt_dirs.py: the same record on all stages
                    # with or without its group-bit-0 filter)
                    yaw, pitch = np.radians(struct.unpack_from("<2f", e, 0xc))
                    mv = np.array([-np.cos(pitch) * np.sin(yaw), -np.sin(pitch), np.cos(pitch) * np.cos(yaw)])
                    md = [round(float(x), 6) for x in mv]
                if grp != 2:
                    continue
                col = [x / 255.0 for x in e[8:11]]   # colA (g = 1: the lerp to colB at +0x2c is not taken), bytes r, g, b
                if ty == 1:
                    amb = col
                elif ty == 0:
                    yaw, pitch = np.radians(struct.unpack_from("<2f", e, 0xc))
                    dv = np.array([np.cos(pitch) * np.sin(yaw), -np.sin(pitch), np.cos(pitch) * np.cos(yaw)])
                    dv = dv * np.array([-1.0, 1.0, 1.0])   # arcade world -> Unity: X mirror
                    dirs.append([round(float(x), 6) for x in dv] + [round(c, 6) for c in col])
                else:
                    print("  ", st, "group-2 light of type", ty, "left out (point lights: attenuation not traced)")
            # "md" last: players before it parse amb + dirs only
            stages[st] = dict(amb=[round(c, 6) for c in (amb or [0, 0, 0])], dirs=dirs[:3], md=md or [0.0, 0.0, 0.0])
            if len(dirs) > 3:
                print("  ", st, len(dirs), "group-2 directional lights, the shader takes 3")
    rig = {}
    for st, v in stages.items():
        rig.setdefault(json.dumps(v, sort_keys=True), []).append(st)
    best = max(rig.values(), key=len)
    print("light rigs:", len(rig), "| most shared:", best)
    songs = []
    import csv
    for r in csv.DictReader(open(inventory, encoding="utf-8")):
        st = (r.get("stage") or "").strip()
        if not st.isdigit() or int(st) == 0:
            continue
        name = "st%03d" % int(st)
        if name not in stages:
            print("   inventory stage", st, "of", r["arcade_live"], r["title"], "has no stage pack: default rig")
            continue
        if r.get("sifas_live", "").strip().isdigit():
            songs.append(dict(live=int(r["sifas_live"]), music=int(r["music"]), stage=name))
        else:
            songs.append(dict(live=0, music=int(r["music"]), stage=name))
    out = dict(v=1, default=best[0], default_shared_by=best, stages=[dict(id=k, **v) for k, v in stages.items()], songs=songs)
    with open(os.path.join(dest, "arcshade_lights.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, indent=1)
    print("wrote", os.path.join(dest, "arcshade_lights.json"), len(stages), "stages,", len(songs), "songs with a fixed stage")


if __name__ == "__main__":
    if sys.argv[1] == "outfit":
        outfit(*sys.argv[2:])
    elif sys.argv[1] == "lights":
        lights(sys.argv[2], sys.argv[3])
