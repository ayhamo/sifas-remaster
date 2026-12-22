"""Static export of an arcade (ll3) stage for the player's arcade-stage prototype (ArcStageModel.cs, switch -arcstage).

usage: .venv/Scripts/python.exe -I -X utf8 notes/arcade_stage/tools/arc_stage_export.py <stage id, e.g. st104> <out dir>
Writes <out dir>/<stage>/: arcstage.json (materials, lights, fog), arcstage.bin (geometry), the colour / mask / normal PNGs and
the cube env map as 6 face PNGs (<name>_f0..5.png, D3D face order +X -X +Y -Y +Z -Z, each face top row first).
Read only on the game data. Never write into unity/Build (the player reads the folder through -arcstagedir).

Sources (notes/arcade_stage/README.md has the trace):
  model.pac  BMAR104 (bmar_dump.parse): nodes (parent by the NODE parent-name pointer, as arcade_export.load), meshes, DRAW
             records (node, mesh, material), MATE (+0x10 vEmissionColor bytes, +0x18 vModifierColor bytes, arcshade.py), the
             BMD .mad (arcshade.parse_mad): per material the vertex + pixel program, mad state m8 / mC / v10 / +0x1c..0x1f / type,
             pass textures (tEnvMap, tMaskMap, tNormalMap ...) with their sampler address bytes, pass params.
  Space      vertices are node-local; world = parent chain without bml_axisNode (Z-up model space, arcade_export.worlds), then
             Unity u = (-x, z, -y) (hd_export.py: axis node Z-up -> Y-up, then the X mirror the dance / camera / lights use).
             The mirror flips handedness: triangle winding is re-derived from the normals per mesh (as hd_export.py).
             arcstage.bin version 5 (12-03, notes/arcade_coverage/st001_floor): a mesh with "rw" in arcstage.json is stored
             node-local (Unity axes: M x local) and drawn with its node's world matrix rw = Mc W Mc^-1 (row-major 4 x 4, rest
             pose; ArcStageShow writes Mc W Mc^-1 of the current pose). As in the arcade, two meshes with the same local data on
             nodes with equal matrices then get bit-equal depths: st001's Glow_Floor_A / Glow_Floor_B (the same 280 tiles,
             coplanar while mot_floor_cross2 runs) baked at their rest worlds were 1.3e-7 apart after the move (B rests 7.09
             under the floor: float32 rounding) and z-fought. The other meshes stay baked at the rest world (no "rw"): skinned
             ones (skin.bin), billboards (ArcStageBillboard), nodes whose rest matrix is singular, mirrored (det < 0) or sheared
             (one Unity Transform cannot hold it), and stages without bml_axisNode (st019: the Rx(+90) top below is not in
             show.json's node chain). Version 5 changes no other byte layout.
  texture.pac btx (tex2png.decode): 2D maps as PNG; cubemap.btx (6 chains, tex2png) as 6 face PNGs.
  data.pac   light_data.lgt (SYM table, as arcshade.lights): s_light_datas 0x34-byte records (FUN_14011d6c0: type 0 dir
             {yaw +0xc, pitch +0x10, colA +8, colB +0x2c}, 1 ambient {colA +8}, 2 point {pos +0x14..+0x1c, colA +8, near +0x20,
             far +0x24, exponent +0x28}); fogData 20 bytes (FUN_14025f570 -> FUN_14011dfb0: colour0 RGBA8, colour1 RGBA8,
             f32 start, end, density; bytes / 255 through the table 0x140b73350 = i / 255.0, init at rva adf20); diffusionData
             and colorCorrectionData (FUN_14025f570 -> the post chain, ArcStagePost.cs) as "post".
Vertex colour: COLOR u8x4 is read by the vertex programs whose first digit is 1 (ll3model-100: COLOR x vModifierColor); the
others output vModifierColor only. Byte order R, G, B, A (untraced: the input-layout DXGI format; the ocean's colour reads blue
in this order).
"""
import io
import json
import os
import re
import struct
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [(__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools"),
                os.path.join(HERE, "..", "..", "arcade_test", "hd_chars", "scripts")]
from arcshade import parse_mad, walk  # noqa: E402
from bmar_dump import chunks, layout, local_matrix, parse  # noqa: E402
from pac_list import parse_arc  # noqa: E402
from tex2png import decode, FORMATS, level_size  # noqa: E402

G = (__import__("os").environ["ARCADE_ROOT"] + r"/Love Live! School idol festival ~after school ACTIVITY~")
M = np.array([[-1.0, 0, 0], [0, 0, 1], [0, -1, 0]])   # Z-up model space -> Unity (hd_export.py)
W2U = np.array([-1.0, 1.0, 1.0])                       # arcade Y-up world -> Unity: X mirror (light directions / positions)


def model_of(files):
    for k, v in files.items():
        if k.startswith("/model.pac/") and v[:8] == b"BMAR104\0":
            return k, v
    raise SystemExit("no BMAR104 in model.pac")


def worlds(b, model):
    """world matrices (Z-up model space, bml_axisNode skipped) with parents by name (arcade_export.load / worlds)"""
    parts = {t: b[8 + o:8 + o + s] for t, _n, o, s, _h in parse_arc(b[8:])}
    p = parts["BML"]
    cs = lambda o: p[o:p.index(b"\0", o)].decode("latin1") if o else None  # noqa: E731
    parents = [cs(struct.unpack_from("<QQ", body, 0)[1]) for tag, body in chunks(p) if tag == "NODE"]
    idx = {}
    for i, n in enumerate(model["nodes"]):
        idx.setdefault(n["name"], i)   # first node of a name (arcade_export.load's lookup)
    out = [None] * len(model["nodes"])
    # no bml_axisNode (st019 only): the model is Y-up as stored (its floor spans x / z, height y -12.5..80.6), the arcade world
    # itself; the Z-up model space used below is that world turned by Rx(+90) (the inverse of the axis node's Rx(-90))
    top = np.eye(4) if any(n["name"] == "bml_axisNode" for n in model["nodes"]) else         np.array(local_matrix(dict(t=(0.0, 0.0, 0.0), r=(np.pi / 2, 0.0, 0.0), s=(1.0, 1.0, 1.0))))

    def world(i, depth=0):
        # parents may come after their children in the node list (st007 BG_spotlight01): resolved recursively
        if out[i] is not None:
            return out[i]
        assert depth < 256, "node parent cycle"
        n = model["nodes"][i]
        par = idx.get(parents[i], -1)
        loc = np.array(local_matrix(n))
        if n["name"] == "bml_axisNode":
            assert par < 0 and np.allclose(n["r"], (-np.pi / 2, 0, 0), atol=1e-4), n
            out[i] = np.eye(4)
        else:
            out[i] = top @ loc if par < 0 else world(par, depth + 1) @ loc
        return out[i]
    for i in range(len(out)):
        world(i)
    return out, parts


def attr(vb, lay, name, n):
    o = lay[name]
    dt = np.float32 if lay[name + "_enc"].startswith("f32") else np.float16
    return vb[:, o:o + n * np.dtype(dt).itemsize].copy().view(dt).astype(np.float64)


def lgt(d):
    syms, p = {}, 0x0C
    while d[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", d, p + 4)
        p += 36
        syms[d[noff:d.index(b"\0", noff)].decode()] = (doff, dsz)
    off, size = syms["s_light_datas"]
    lights = []
    for k in range(size // 52):
        e = d[off + 52 * k: off + 52 * k + 52]
        grp, ty = struct.unpack_from("<II", e, 0)
        lights.append(dict(grp=grp, ty=ty, col=[x / 255.0 for x in e[8:12]], f=struct.unpack_from("<10f", e, 0xc)))
    fog = None
    if "fogData" in syms:
        o, s = syms["fogData"]
        assert s == 20, s
        fd = d[o:o + s]
        fog = [x / 255.0 for x in fd[:8]] + list(struct.unpack_from("<3f", fd, 8))
    # post (FUN_14025f570 -> device +0x348 / +0x350, ArcStagePost.cs): diffusionData {f32 textureStep, f32 w (+0x6c), f32 power
    # (+0x70), RGBA8 colour}, colorCorrectionData 5 f32 (all 1.0 = off)
    post = {}
    if "diffusionData" in syms:
        o, s = syms["diffusionData"]
        assert s == 16, s
        dd = d[o:o + s]
        post["diffusion"] = list(struct.unpack_from("<3f", dd, 0)) + [x / 255.0 for x in dd[12:16]]
    if "colorCorrectionData" in syms:
        o, s = syms["colorCorrectionData"]
        assert s == 20, s
        post["cc"] = list(struct.unpack_from("<5f", d, o))
    return lights, fog, post


def light_rig(lights, group):
    """the records of one group: ambient, directional (Unity direction the light travels, arcshade.lights), point"""
    amb, dirs, pts = [0.0, 0.0, 0.0], [], []
    for li in lights:
        if li["grp"] != group:
            continue
        c = li["col"]
        if li["ty"] == 1:
            amb = c[:3]
        elif li["ty"] == 0:
            yaw, pitch = np.radians(li["f"][:2])
            dv = np.array([np.cos(pitch) * np.sin(yaw), -np.sin(pitch), np.cos(pitch) * np.cos(yaw)]) * W2U
            dirs += [float(x) for x in dv] + c[:4]
        elif li["ty"] == 2:
            pos = np.array(li["f"][2:5]) * W2U   # record +0x14..+0x1c
            pts += [float(x) for x in pos] + c[:4] + [float(x) for x in li["f"][5:8]]   # near +0x20, far +0x24, exponent +0x28
        else:
            print("  light group", group, "type", li["ty"], "left out (spot lights: not in this prototype)")
    return amb, dirs, pts


def main():
    st, out = sys.argv[1], sys.argv[2]
    dest = os.path.join(out, st)
    assert "unity/build" not in os.path.abspath(dest).replace("\\", "/").lower(), "never write into unity/Build"
    os.makedirs(dest, exist_ok=True)
    files = dict(walk(open(f"{G}/stage/{st}.pac", "rb").read()))
    mkey, b = model_of(files)
    model = parse(b)
    wm, parts = worlds(b, model)
    mad = parse_mad(parts["BMD"])
    mates = [body for tag, body in chunks(parts["BML"]) if tag == "MATE"]
    assert len(mates) == len(model["materials"])
    btx = {re.sub(r"\.(btx|tga|dds)$", "", k.split("/")[-1], flags=re.I).lower(): v for k, v in files.items()
           if k.startswith("/texture.pac/") and v[:4] == b"btx\0"}
    written = {}

    def png(name, cube=False):
        if not name:
            return ""
        key = re.sub(r"\.(btx|tga|dds)$", "", name, flags=re.I).lower()
        if key in written:
            return written[key]
        d = btx.get(key)
        if d is None:
            print("  missing texture", name)
            written[key] = ""
            return ""
        img = decode(d)
        w, h = struct.unpack_from("<HH", d, 8)
        if cube != (img.size[0] == 6 * w):
            # a 2D texture in a cube slot (st090 / 091 / 113 / 190 / 290 water: colchip_white) or a cube in a 2D slot (st109):
            # the view's dimension does not match the shader's (D3D11: undefined, no D3D debug run here; untraced): the term
            # that samples it is left out
            print("  texture", name, "is", "2D" if cube else "a cube", "in a", "cube" if cube else "2D", "slot: left out")
            return ""
        if cube:
            for f in range(6):
                img.crop((f * w, 0, (f + 1) * w, h)).save(os.path.join(dest, f"{key}_f{f}.png"))
        else:
            img.save(os.path.join(dest, key + ".png"))
        written[key] = key
        return key

    mats, mat_index = [], {}

    def material(ma):
        if ma in mat_index:
            return mat_index[ma]
        mname, tname = model["materials"][ma]
        r = mad.get(mname)
        mate = mates[ma]
        rec = dict(name=mname, prog="ll3model", col=png(tname), vs="000", ps="00000000", lit=0, atest=0, aref=0, blend=0, blendRow=1, zwrite=1,
                   type=0, prio=128, v10=0, env="", envt="", msk="", nrm="", nrm2="", spm="", lmp="", sdw="", fur="", mskWrap=0, nrmWrap=0,
                   envtWrap=0, spmWrap=0, lmpWrap=0, sdwWrap=0, furWrap=0, nrm2Wrap=0, envMode=0, rim=0,
                   spec=[0, 0, 0, 20], emis=[0, 0, 0, 1], envc=[1, 1, 1, 0], test=[1, 0, 0, 0], rimc=[0, 0, 0, 0], rimp=[0, 1, 0, 0],
                   base=[1, 1, 1, 1], nscr=[0, 0, 0, 0], mscr=[0, 0, 0, 0], nadj=[1, 1, 0, 0], nadj2=[1, 1, 0, 0], nscr2=[0, 0, 0, 0],
                   cubep=[0, 0, 0, 0], cubes=[0, 0, 0, 0], furp=[0, 0, 0, 0], furv=[0, 0, 0, 0], furfs=[0, 1, 0, 1],
                   mod=[x / 255.0 for x in mate[0x18:0x1c]], memis=[x / 255.0 for x in mate[0x10:0x14]])
        if r is None:
            print("  material", mname, "not in the .mad: plain unlit")
        elif not r["passes"]:
            # .mad row with pass start 0xffff, count 0 (37 drawn materials on 16 stages): the exe's built-in default programs
            # (stghook mode 4 on 1900, st111 trs: VS 95c25e24, PS 466ab75b lit / bb6bd394 unlit by the lit flag; ArcStage.shader
            # _Prog 4). Their vSpecularParam is the MATE colour bytes 0x1c..0x1e / 255 and the float at 0x24 (hooked: a1a1a1, 16).
            rec["prog"] = "nopass"
            rec["spec"] = [mate[0x1c] / 255.0, mate[0x1d] / 255.0, mate[0x1e] / 255.0, struct.unpack_from("<f", mate, 0x24)[0]]
            print("  material", mname, "has no passes in the .mad: built-in default program, spec", rec["spec"])
        if r is not None:
            sh = [p["sh"] or "" for p in r["passes"]]
            # passes: [vertex program, pixel program] (every drawn stage material)
            vsp, psp = r["passes"][:1], r["passes"][1:]
            assert not r["passes"] or (len(r["passes"]) == 2 and re.match(
                r"(ll3model-\d{3}|ll3model_nofog-\d\d|ll3monitor|water|sea|fur_simple-0)$", sh[0]) and re.match(
                r"(ll3model-\d{8}|ll3model_nofog-\d{3}|ll3monitor|water-\d\d|sea-\d{4}|fur_simple-\d{5})$", sh[1])), (mname, sh)
            b1c = bytes.fromhex(r["b1c"])
            v10 = r["v10"]
            rec.update(v10=v10, lit=int(v10 & 0x10 != 0), atest=int(v10 & 0x8 != 0), zwrite=int(v10 & 0x4 != 0),
                       aref=b1c[2], blend=int(b1c[1] != 1), blendRow=b1c[1], type=r["type"])
            # draw priority (night J 12-03): .mad +0x1c when mask +8 bit 0x20 (341140 -> material +0x85, default 128: hooked
            # on st014, stghook mode 14), the high byte of the draw lists' sort key; see "sc" below
            rec["prio"] = b1c[0] if r["m8"] & 0x20 else 128
            # blendRow: mad +0x1d is the row of the blend table 0x140724fb0 (notes/arcade_coverage/efx_rt/RUNTIME_render.md:
            # 0 alpha, 1 opaque, 2 additive, 3 reverse subtract, 4 multiply DEST_COLOR / ZERO, ...). Stage census (tools/
            # blend_census.py): rows 0 (72 materials), 1 (1449), 2 (42), 3 (8), 4 (4). Hooked (stghook mode 7, st112 on 1380):
            # sky_grad_mt (+0x1d = 4) draws with SrcBlend DEST_COLOR, DestBlend ZERO; mountain_mt / whiteline_mt (0) SRC_ALPHA /
            # INV_SRC_ALPHA; the opaque ones (1) blend off.
            assert b1c[3] == 6 or not rec["atest"], (mname, "alpha function", b1c[3])
        if r is not None and r["passes"]:
            vname, pname = vsp[0]["sh"], psp[0]["sh"]
            rec["vs"] = vname.split("-")[1] if "-" in vname else ""
            rec["ps"] = pname.split("-")[1] if "-" in pname else ""
            fam = pname.split("-")[0]
            rec["prog"] = {"ll3model": "ll3model", "ll3model_nofog": "nofog", "ll3monitor": "monitor", "water": "water", "sea": "sea",
                           "fur_simple": "fur"}[fam]
            dg = rec["ps"]
            P = {n: [round(float(x), 6) for x in v] for n, v in psp[0]["prm"]}
            PV = {n: [round(float(x), 6) for x in v] for n, v in vsp[0]["prm"]}
            for k, n in (("spec", "vSpecularParamFs"), ("emis", "gEmissionColor"), ("envc", "gEnvironmentColor"),
                         ("test", "gTestParameter"), ("rimc", "gRimLightColor"), ("rimp", "gRimLightParameter"),
                         ("base", "gBaseColor"), ("nscr", "gNormalScroll"), ("mscr", "gMaskScroll"), ("nadj", "gNormalUvAdjust"),
                         ("nadj2", "gNormalUvAdjust2"), ("nscr2", "gNormalScroll2"), ("cubep", "vCubePos"), ("cubes", "vCubeSize"),
                         ("furfs", "vFsFurParamter")):
                rec[k] = P.get(n, rec[k])
            rec["furp"] = PV.get("vFurParameter", rec["furp"])
            rec["furv"] = PV.get("vVsFurVelocity", rec["furv"])
            T = {slot: (t, adr) for slot, t, adr in psp[0]["tex"]}

            def tex(slot, key, cube=False):
                t, adr = T.get(slot, (None, "0101"))
                if not t:
                    print("  material", mname, pname, "has no", slot)
                    return
                rec[key] = png(t, cube=cube)
                if not cube:
                    rec[key + "Wrap"] = int(adr == "0000")
            if rec["prog"] in ("ll3model", "nofog"):
                # ll3model-ABCDEFGH (notes/arcade_shading/README.md, the stage dumps notes/arcade_stage/work/shaders): A spec map,
                # B normal map, C lightmap, D toon (no stage material), E env (1 sphere, 2 planar, 3 cube), F rim, G mask, H sdw;
                # ll3model_nofog-000: the 00000000 program without fog
                dg = dg if len(dg) == 8 else "00000000"
                if dg[3] != "0":
                    print("  material", mname, pname, "toon digit: not ported (no stage material had one)")
                if dg[0] == "1":
                    tex("tSpecularMap", "spm")
                if dg[1] == "1":
                    tex("tNormalMap", "nrm")
                if dg[2] == "1":
                    tex("tLightMap", "lmp")
                if dg[4] == "3":
                    tex("tEnvMap", "env", cube=True)
                elif dg[4] in "12":
                    tex("tEnvMap", "envt")
                rec["envMode"] = int(dg[4])
                rec["rim"] = int(dg[5] == "1")
                if dg[6] == "1":
                    tex("tMaskMap", "msk")
                if dg[7] == "1":
                    tex("tSssTexture", "sdw")
                if dg[2] not in "01" or dg[5] not in "01" or dg[7] not in "01":
                    print("  material", mname, pname, "digit values not ported")
            elif rec["prog"] == "water":
                # water-XY: X spec map, Y mask (x emission, z env); normal map scrolled, cube env, rim
                tex("tNormalMap", "nrm")
                tex("tEnvMap", "env", cube=True)
                if dg[0] == "1":
                    tex("tSpecularMap", "spm")
                if dg[1] == "1":
                    tex("tMaskMap", "msk")
                rec["envMode"], rec["rim"] = 3, 1
            elif rec["prog"] == "sea":
                # sea-1000: two scrolled normal maps, 2 directional lights + the light prepass; sea-1011: + box-projected cube env, rim
                tex("tNormalMap", "nrm")
                tex("tNormalMap2", "nrm2")
                if dg == "1011":
                    tex("tEnvMap", "env", cube=True)
                    rec["envMode"], rec["rim"] = 3, 1
            elif rec["prog"] == "fur":
                tex("tFurMap0", "fur")
        # UV transform: MATE +0x38 offset, +0x30 scale (vTexCoordOfs / vTexCoordScl: u = (u + ofs.x) scl.x, v = 1 - (1 - (v +
        # ofs.y)) scl.y). The ll3model vertex programs apply it (their asm); fur_simple, water,
        # sea and ll3monitor pass TEXCOORD0 through. 12 materials on 8 stages have a scale (stage_audit/tools/mate_uv.py), every
        # one ll3model except st008 s08_BGyuka_mt (fur); written only when not identity: [ofs.x, ofs.y, scl.x, scl.y]
        uvt = list(struct.unpack_from("<2f", mate, 0x38) + struct.unpack_from("<2f", mate, 0x30))
        if rec["prog"] == "ll3model" and uvt != [0.0, 0.0, 1.0, 1.0]:
            rec["uv"] = uvt
        mat_index[ma] = len(mats)
        mats.append(rec)
        return mat_index[ma]

    meshes, blob, skin_blob = [], [b"ASTG", struct.pack("<ii", 5, len(model["draws"]))], []
    has_axis = any(n["name"] == "bml_axisNode" for n in model["nodes"])
    Mc = np.eye(4)
    Mc[:3, :3] = M
    lo, hi = np.full(3, 1e9), np.full(3, -1e9)
    mesh_raw = [body for tag, body in chunks(parts["BML"]) if tag == "MESH"]
    assert len(mesh_raw) == len(model["meshes"])
    # .mad node table (header +0x8 u16 count, +0x14 offset, 0x60-byte entries: +4 name, +8 field mask; FUN_140341140 applies
    # them to the model's nodes by name + hash, 2e5f40): mask bit 0 -> node +0xf8 = entry byte +0x21, the billboard mode. A draw
    # of a node with mode != 0 (2e6be0 -> 2fbcf0) gets rotation = camera frame x the node's local matrix, translation = the node's
    # world: the frame by mode 1 / 5 camera +0x240 (the yaw frame), 2 / 6 +0x200 (the camera times Rz(-roll): yaw and pitch),
    # else +0x1c0 (the camera rotation, camera 2ecf00); modes 4..6 add the camera position (none in the stages). Stages: st006
    # moonball 2, st012 stageball x8 2 (hooked: their draws' mWV rotation is the identity), st102-104 st_ball_light 1.
    bbm, npm = {}, {}
    bmd = parts["BMD"]
    for i in range(struct.unpack_from("<H", bmd, 8)[0]):
        e = struct.unpack_from("<I", bmd, 0x14)[0] + 0x60 * i
        no, mask = struct.unpack_from("<II", bmd, e + 4)
        if mask & 1 and bmd[e + 0x21]:
            bbm[bmd[no:bmd.index(b"\0", no)].decode("latin1")] = bmd[e + 0x21]
        if mask & 2:   # node +0xfd = entry byte +0x20 (default 128): the low byte of the draw lists' sort key
            npm.setdefault(bmd[no:bmd.index(b"\0", no)].decode("latin1"), bmd[e + 0x20])
    # Draw order (night J 12-03, notes/arcade_coverage/night_j): the model draws its items (one per DRAW) from three lists
    # (344790: material +0x8d -> list 2, +0x8c -> list 1, else 0; 341140 sets +0x8c = (.mad type == 2), +0x8d = (type == 3)),
    # each sorted every frame (2e6fb0 -> 3448d0, flag 0x4000) by key = material prio << 8 | node prio ascending, then by item
    # +0xa8 = the distance from the camera to the item's world bounding sphere centre: list 0 ascending (near first), lists 1 / 2
    # descending (stable merge sorts 344c30 / 344e10). The sphere is the draw node's (BML NODE +0x4c x, y, z, +0x58 r, node
    # space; item +0x70 local, +0x80 world: hooked on st014, the multi-mesh nodes share it). "sc": that centre in the mesh's
    # (root) Unity space at the rest pose; "np": the node prio.
    nsph = [struct.unpack_from("<3f", body, 0x4c) for tag, body in chunks(parts["BML"]) if tag == "NODE"]
    assert len(nsph) == len(model["nodes"])
    # "mdl" (night N 12-03, notes/arcade_coverage/night_n): the whole model's sphere, BML MDL +0x18 centre, +0x24 radius. The
    # screen layers sort the stage's ModelRenderer against the members and effects by |camera - renderer+0x90| (2ee950), filled
    # from model +0x2c0 = the model's world translation + the MDL centre as stored, not rotated by the axis node (3477c0); hooked
    # (stghook mode 15): st104 (-192.87, -16.70, 1140.18) r 3522.6, st101 (-1.34, -37.12, -3.67) r 108.8, the renderer bytes
    # exactly. So the raw triple is an arcade (Y-up) world point; here in Unity space under the stage root, (-x, y, z) as the
    # lasers (ArcStageLasers), root translation 0 on every stage.
    mdl = [struct.unpack_from("<4f", body, 0x18) for tag, body in chunks(parts["BML"]) if tag.rstrip("\0") == "MDL"]
    assert len(mdl) == 1, "MDL chunks: %d" % len(mdl)
    mdl = [round(-float(mdl[0][0]), 5), round(float(mdl[0][1]), 5), round(float(mdl[0][2]), 5), round(float(mdl[0][3]), 5)]
    for node, mi, ma in model["draws"]:
        me = model["meshes"][mi]
        skinned = bool(me["fmt"] & 0x40000000)
        k = material(ma)
        rec = mats[k]
        lay = layout(me["fmt"], me["extra4"])
        hcol = None
        if lay["stride"] == me["stride"] - 4 and rec["prog"] == "fur":
            # fur_simple-0 reads TEXCOORD2.x (the shell height h, 0 .. 1 in vFurParameter.y steps, the shells are baked into
            # the mesh): the 4 bytes after the layout's attributes (st007 park_shibafu: 16 shells, h = i / 15)
            hcol = lay["stride"]
        else:
            assert lay["stride"] == me["stride"], (me["name"], hex(me["fmt"]), lay["stride"], me["stride"])
        vb = np.frombuffer(me["vb"], np.uint8).reshape(me["nvtx"], me["stride"])
        W = wm[node]
        pos = attr(vb, lay, "position", 3)
        P = ((np.c_[pos, np.ones(len(pos))] @ W.T)[:, :3]) @ M.T
        if abs(np.linalg.det(W[:3, :3])) < 1e-12:
            # a zero scale in the node chain (st090 / st113 / st190 / st290): the mesh collapses as in the arcade; normals from
            # the pseudo-inverse
            print("  mesh", me["name"], "node", model["nodes"][node]["name"], "has a singular world matrix (zero scale)")
            Ni = np.linalg.pinv(W[:3, :3]).T
        else:
            Ni = np.linalg.inv(W[:3, :3]).T
        nrm = attr(vb, lay, "normal", 3) @ Ni.T @ M.T
        # the cube env's normal (version 3): the ll3model vertex programs (ll3model-x3x) pass mW x normal to the pixel program
        # (TEXCOORD8 / 9) without normalising, and the pixel program reflects the view ray about it as is (R = I - 2 (I.n) n,
        # ll3model 214bd86c / 1637f89c, stghook mode 11 12-02). The stage normals are not unit: st006 stage_mesh / yuka_mesh
        # 0.654, lightbox030 0.242 (work/nlen_all.py: most stages have such meshes, some vary per vertex), so the floor's
        # reflection runs nearly level and picks up the cube's horizon (the light pillars: the floor streaks under the boxes).
        envn = attr(vb, lay, "normal", 3) @ W[:3, :3].T @ M.T
        if skinned:
            # skinned (st003 seagull, st011 / st015 / st105 flags, st014 Box003 / 005): 8 influences (f32x4 weights + u8x4
            # palette indices, twice), palette entry = node world x inverse bind (MTXP; bmar_dump's skin, the VS's mPallet[256],
            # FUN_1402f0450 binds it), normals by the same matrix; the draw nodes are the identity. Baked here at the rest pose
            # (not the bind pose: W_rest inv != I on st014 / st015 / st105); ArcStageShow re-skins from skin.bin per frame.
            so = lay["skin"]
            wts = np.c_[vb[:, so:so + 16].copy().view("<f4"), vb[:, so + 20:so + 36].copy().view("<f4")].astype(np.float64)
            bis = np.c_[vb[:, so + 16:so + 20], vb[:, so + 36:so + 40]].astype(np.int64)
            S = np.array([wm[n] @ np.array(inv) for n, inv in model["palette"]])
            Sv = np.einsum("vk,vkij->vij", wts, S[bis])
            raw_p, raw_n = pos.copy(), attr(vb, lay, "normal", 3)
            P = (np.einsum("ij,vjk,vk->vi", W[:3, :], Sv, np.c_[pos, np.ones(len(pos))])) @ M.T
            nrm = np.einsum("ij,vjk,vk->vi", W[:3, :3], Sv[:, :3, :3], raw_n) @ M.T
            envn = nrm.copy()   # rest pose (no skinned mesh has a cube env material)
            used = sorted({int(x) for x in np.unique(bis[wts != 0])})
            remap = {b_: i for i, b_ in enumerate(used)}
            loc = np.vectorize(lambda x: remap.get(int(x), 0))(bis).astype(np.uint8)
            names = [model["nodes"][model["palette"][b_][0]]["name"] for b_ in used]
            sk = [struct.pack("<iii", len(meshes), len(used), len(pos))]
            for b_, nm in zip(used, names):
                e = nm.encode("utf-8")
                sk += [struct.pack("<i", len(e)), e, np.array(model["palette"][b_][1]).astype("<f4").tobytes()]
            sk += [raw_p.astype("<f4").tobytes(), raw_n.astype("<f4").tobytes(), wts.astype("<f4").tobytes(), loc.tobytes()]
            skin_blob.append(b"".join(sk))
            print("  mesh", me["name"], "is skinned:", len(used), "bones, baked at the rest pose, skin.bin")
        nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-12)
        uv = attr(vb, lay, "uv0", 2)
        col = vb[:, lay["color"]:lay["color"] + 4].copy() if "color" in lay else np.full((len(P), 4), 255, np.uint8)
        tris = np.frombuffer(me["ib"], np.uint16).reshape(-1, 3).astype(np.int64)
        a, bb, c = P[tris[:, 0]], P[tris[:, 1]], P[tris[:, 2]]
        flip = (np.cross(bb - a, c - a) * (nrm[tris[:, 0]] + nrm[tris[:, 1]] + nrm[tris[:, 2]])).sum() < 0
        if flip:
            tris = tris[:, ::-1]
        tan = None
        if rec["nrm"] and "tangent" in lay:
            t = attr(vb, lay, "tangent", 3) @ W[:3, :3].T @ M.T
            bn = attr(vb, lay, "binormal", 3) @ W[:3, :3].T @ M.T
            w = np.where((np.cross(nrm, t) * bn).sum(1) < 0, -1.0, 1.0)
            tan = np.c_[t / np.maximum(np.linalg.norm(t, axis=1, keepdims=True), 1e-12), w]
        lo, hi = np.minimum(lo, P.min(0)), np.maximum(hi, P.max(0))
        # cull: BML MESH chunk byte 0x5e != 0 -> the arcade draws the mesh with D3D11_CULL_NONE, 0 -> CULL_BACK. Hooked (stghook
        # mode 7, drawseq.py, 29 stages, 754 unambiguous meshes): 0x5e = 0 on all 680 drawn cull back, 1 or 255 on all 74 drawn
        # cull none (st019 every mesh, the st003 palms, st016 flowers, st008 page / sunray02); no mad or MATE byte separates them
        meshes.append(dict(name=me["name"], node=model["nodes"][node]["name"], mat=k, flip=int(flip), skin=int(skinned),
                           dbl=int(mesh_raw[mi][0x5e] != 0)))
        nn = model["nodes"][node]["name"]
        meshes[-1]["np"] = int(npm.get(nn, 128))
        meshes[-1]["sc"] = [round(float(x), 5) for x in (W @ np.r_[nsph[node], 1.0])[:3] @ M.T]
        # version 5: node-local storage (see the header) where one Unity Transform holds the rest matrix
        W3 = W[:3, :3]
        cn = W3 / np.maximum(np.linalg.norm(W3, axis=0, keepdims=True), 1e-12)
        ortho = max(abs(cn[:, 0] @ cn[:, 1]), abs(cn[:, 0] @ cn[:, 2]), abs(cn[:, 1] @ cn[:, 2])) < 1e-5
        if has_axis and not skinned and nn not in bbm and np.linalg.det(W3) > 1e-12 and ortho:
            # node-local: positions M x local; normals M x local (unit: Unity applies the node matrix's inverse transpose); the
            # cube env normal M x local at the length of the baked one (ArcStage.shader keeps the stored length, |W n|); tangents
            # M x local with the sign w as baked (taken against the world normal). The winding (flip, from the world positions)
            # holds: rw keeps orientation (det W > 0). sc: the node-local sphere centre (ArcStageOrder transforms it)
            rw = Mc @ W @ Mc.T
            meshes[-1]["rw"] = [float(x) for x in rw.reshape(-1)]
            meshes[-1]["sc"] = [round(float(x), 5) for x in np.array(nsph[node], dtype=np.float64) @ M.T]
            elen = np.linalg.norm(envn, axis=1, keepdims=True)
            P = pos @ M.T
            nrm = attr(vb, lay, "normal", 3) @ M.T
            nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-12)
            envn = nrm * elen
            if tan is not None:
                tl = attr(vb, lay, "tangent", 3) @ M.T
                tan = np.c_[tl / np.maximum(np.linalg.norm(tl, axis=1, keepdims=True), 1e-12), tan[:, 3]]
        if nn in bbm and not skinned:
            # billboard: [mode, K (3 x 3 row-major: local 3 x 3 x the rest world 3 x 3 inverse, model space), rest world translation]
            K = np.array(local_matrix(model["nodes"][node]))[:3, :3] @ np.linalg.inv(W[:3, :3])
            meshes[-1]["bb"] = [float(bbm[nn])] + [float(x) for x in K.reshape(-1)] + [float(x) for x in W[:3, 3]]
        blob += [struct.pack("<iiii", len(P), tris.size, 1 if tan is not None else 0, 1 if hcol is not None else 0),
                 P.astype("<f4").tobytes(), nrm.astype("<f4").tobytes(), uv.astype("<f4").tobytes(), col.astype(np.uint8).tobytes()]
        if tan is not None:
            blob.append(tan.astype("<f4").tobytes())
        if hcol is not None:
            blob.append(vb[:, hcol:hcol + 4].copy().view("<f4").tobytes())
        blob.append(tris.astype("<i4").tobytes())
        blob.append(envn.astype("<f4").tobytes())   # version 3: the raw env normal, Unity axes (ArcStage.shader TEXCOORD3)
        # version 4: the second UV set (vertex format bit 0x1000 / 0x4000; i32 1 + f32x2 per vertex, else i32 0). The ll3model
        # vertex programs with TEXCOORD1 (variant bit 0x800, stage_feas/shaders ll3model-000_g1_800: o3.zw = TEXCOORD1 with the
        # same vTexCoordOfs / Scl as o3.xy = TEXCOORD0) pass it as TEXCOORD4.zw, where the lightmap programs (ll3model-xx1xxxxx,
        # PS 00100101: t6 at v3.zw) read tLightMap; without it o3.zw = o3.xy. 9 stages have it, on their lightmapped meshes
        # (st019 lawn_green: uv0 tiled -26 .. 27, uv1 0 .. 1)
        if "uv1" in lay:
            blob += [struct.pack("<i", 1), attr(vb, lay, "uv1", 2).astype("<f4").tobytes()]
        else:
            blob.append(struct.pack("<i", 0))
    lk = [k for k in files if k.endswith("light_data.lgt")]
    lights, fog, post = lgt(files[lk[0]])
    amb, dirs, pts = light_rig(lights, 1)
    js = dict(v=2, stage=st, model=mkey, amb=amb, dirs=dirs, points=pts, fog=fog or [0.0] * 11, post=post, mats=mats, meshes=meshes, mdl=mdl)
    with open(os.path.join(dest, "arcstage.bin"), "wb") as f:
        f.write(b"".join(blob))
    # skin.bin (skinned meshes only): "ASKN", v1, count; per mesh: mesh index, bones, vertices; per bone: name (i32 length +
    # utf-8), inverse bind (f32 4x4 row-major, column vectors); raw model-space positions, normals (f32x3), 8 weights (f32),
    # 8 bone indices into the mesh's bone list (u8)
    sp = os.path.join(dest, "skin.bin")
    if skin_blob:
        with open(sp, "wb") as f:
            f.write(b"ASKN" + struct.pack("<ii", 1, len(skin_blob)) + b"".join(skin_blob))
    elif os.path.exists(sp):
        os.remove(sp)
    with open(os.path.join(dest, "arcstage.json"), "w", encoding="utf-8") as f:
        json.dump(js, f, indent=1)
    print(f"{st}: {len(meshes)} meshes, {len(mats)} materials ({sum(m['lit'] for m in mats)} lit), "
          f"{len([v for v in written.values() if v])} textures, bounds {lo.round(1)} .. {hi.round(1)}")
    print("  group-1 lights: ambient", np.round(amb, 3), "dirs", np.round(dirs, 3), "points", np.round(pts, 3))
    print("  fog", np.round(js["fog"], 3))
    print("  post", post)


if __name__ == "__main__":
    main()
