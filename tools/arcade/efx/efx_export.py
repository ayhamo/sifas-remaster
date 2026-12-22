"""Arcade costume effects (bl::efx, ef.pac) -> player data folder ArcadeOutfits/_efx/ for ArcEfx.cs.

What the arcade attaches to an outfit (dress_data.bin of chr/cNN/dNNN/dNNN.pac, symbols found by name like
notes/arcade_coverage/render/scripts/dress3.py; layouts traced by efx_rt, PROGRESS.md):
  s_offscreen_ef_data  {u32 effect id, u32 w, u32 h, pad, 8 x char* material}: the effect drawn into a w x h render
                       target that replaces texture slot 0 of the named materials (ll3::OffscreenEf 11f300 / 2fa120)
  s_constraint_ef_data 0x40 per record {u32 effect id, pad, char* node, u8x4 rgb (+0x10, alpha forced 0xff),
                       4 f32 instance colour (+0x14), 7 f32 create params (+0x24)} (cbca0)
Written (one folder, everything the player reads):
  ef_NNN.efx           the raw efx entry of ef_NNN_*.efxa (ArcEfx.cs parses it at the loader's file offsets)
  ef_NNN_tK.png        texture record K of the effect (efxa tex entry, else ef_common.pac), decoded by tex2png
  ef_NNN_<model>.efm   a model of a renderer-5 emitter ("EFM1", see write_model), arcade model space
  efx.json             {"v":1,"effects":[{id, file, tex[], models[{name,file}]}],
                        "outfits":[{key "c<member>_<series>", off[{eff,w,h,mats[]}], con[{eff,node,rgb[3],f[11]}]}]}
Only effects that some outfit of the installed set uses and that exist in ef.pac are written (ids 251-253 do not exist,
efx_fmt FORMAT.md 1); those records are listed in efx.json with "missing": true so the player can log them.
efx_ps4.py then adds 251-253 from the PS4 game.

usage: efx_export.py <out dir> [series ...]       default series: every series with an effect record
Python: python -I -X utf8 tools/arcade/efx/efx_export.py <out>
A series filter (e.g. d017) exports that subset only, and its efx.json lists only those outfits. So a filtered run refuses
an out dir that already holds an efx.json (it would replace a full export with the subset): give it a new folder.
The run stops with exit 1 before writing anything on an unknown series name, when no outfit pac matched, or when no
outfit has an effect record. efx.json is written to efx.json.part and then moved over the old file.
"""
import glob
import json
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [HERE, (__import__("os").environ["ARCADE_ROOT"] + r"/ref/love-live-sif-pc/repository/tools")]
import efxa  # noqa: E402

GAME = efxa.GAME
# arclib.tree (pac walk): the script dress3.py uses
RENDER_SCRIPTS = (__import__("os").environ["SIFAS_DEV"] + r"/notes/arcade_coverage/render/scripts")


def syms(m):
    """symbol table of a dress_data.bin: name -> (data offset, data size). The reader of render/scripts/lgt.py, kept
    here because importing lgt runs its stage scan (module body)."""
    out = {}
    p = 0x0C
    while m[p:p + 4] == b"SYM\0":
        _sz, _fl, doff, noff, _h, dsz = struct.unpack_from("<IIQQII", m, p + 4)
        p += 36
        out[m[noff:m.index(b"\0", noff)].decode()] = (doff, dsz)
    return out


def dress_records(series_filter):
    sys.path.insert(0, RENDER_SCRIPTS)
    import arclib  # noqa: E402

    def cs(d, q):
        return d[q:d.find(b"\0", q)].decode("latin1") if 0 < q < len(d) else None
    out = {}
    pacs = [(f, f[len(arclib.G) + 1:].replace("\\", "/").split("/"))
            for f in sorted(glob.glob(arclib.G + "/chr/c*/d*/d*.pac"))]
    unknown = series_filter - {parts[2] for f, parts in pacs}
    if unknown:
        sys.exit("unknown series: %s (no chr/cNN/<series>/ folder)" % " ".join(sorted(unknown)))
    matched = 0
    for f, parts in pacs:
        arc_id, series = int(parts[1][1:]), parts[2]
        if series_filter and series not in series_filter:
            continue
        # SIFAS member id of the outfit folder: arcade c01-c09 as is, Aqours c11-c19 -> 101-109 (arc_props.py)
        member = arc_id if arc_id < 10 else arc_id + 90 if 11 <= arc_id <= 19 else None
        if member is None:
            continue
        matched += 1
        for p, mg, nn, d in arclib.tree(open(f, "rb").read()):
            if not p.endswith("dress_data.bin"):
                continue
            sy = syms(d)
            rec = {"key": "c%d_%s" % (member, series), "off": [], "con": []}
            if "s_constraint_ef_data" in sy:
                off, size = sy["s_constraint_ef_data"]
                for k in range(size // 0x40):
                    r = d[off + 0x40 * k: off + 0x40 * (k + 1)]
                    eid, = struct.unpack_from("<I", r, 0)
                    rec["con"].append({"eff": eid, "node": cs(d, struct.unpack_from("<Q", r, 8)[0]),
                                       "rgb": list(r[0x10:0x13]), "f": list(struct.unpack_from("<11f", r, 0x14))})
            if "s_offscreen_ef_data" in sy:
                off, size = sy["s_offscreen_ef_data"]
                r = d[off:off + size]
                a, w, h, _ = struct.unpack_from("<4I", r, 0)
                mats = [cs(d, struct.unpack_from("<Q", r, k)[0]) for k in range(0x10, size, 8)]
                rec["off"].append({"eff": a, "w": w, "h": h, "mats": [m for m in mats if m]})
            if rec["off"] or rec["con"]:
                out[rec["key"]] = rec
    if not matched:
        sys.exit("no outfit pac matched under %s/chr (series: %s)" % (arclib.G, " ".join(sorted(series_filter)) or "all"))
    if not out:
        sys.exit("%d outfit pacs matched, none has an effect record: nothing written" % matched)
    return [out[k] for k in sorted(out)]


def write_model(path, b):
    """BMAR104 'mdl' entry -> EFM1: u32 'EFM1', i32 nSub; per draw: i32 nv, i32 ni, nv*3f position (model space: every
    node's world matrix applied, the bml_axisNode included, i.e. the space the model renderer draws the model in),
    nv*2f uv (as stored, D3D v down), ni*i32 triangle indices. Arcade handedness; the player mirrors after the particle
    matrix."""
    from bmar_dump import parse, layout, local_matrix, mat_mul, chunks
    from pac_list import parse_arc
    model = parse(b)
    # parent = the nearest earlier node named by NODE +8 (parent name; hd_export.py / arc_props.py do the same: the
    # +0x60 word is not an index in these files)
    p = {tag: b[8 + off:8 + off + size] for tag, _n, off, size, _h in parse_arc(b[8:])}["BML"]
    pnames = [p[q:p.index(b"\0", q)].decode("latin1") if q else "" for q in
              (struct.unpack_from("<Q", body, 8)[0] for tag, body in chunks(p) if tag == "NODE")]
    world, last = [], {}
    for i, n in enumerate(model["nodes"]):
        loc = local_matrix(n)
        par = last.get(pnames[i], -1)
        world.append(loc if par < 0 else mat_mul(world[par], loc))
        last[n["name"]] = i
    subs = []
    for node, mesh_i, _mat in model["draws"]:
        m = model["meshes"][mesh_i]
        lay, w = layout(m["fmt"], m["extra4"]), world[node]
        pos, uv = [], []
        for v in range(m["nvtx"]):
            o = v * m["stride"]
            x, y, z = struct.unpack_from("<3f", m["vb"], o)
            pos.append([w[i][0] * x + w[i][1] * y + w[i][2] * z + w[i][3] for i in range(3)])
            uv.append(struct.unpack_from("<2f" if lay["uv0_enc"] == "f32x2" else "<2e", m["vb"], o + lay["uv0"])
                      if "uv0" in lay else (0.0, 0.0))
        idx = struct.unpack_from("<%dH" % m["nidx"], m["ib"])
        subs.append((pos, uv, idx))
    with open(path, "wb") as f:
        f.write(b"EFM1" + struct.pack("<i", len(subs)))
        for pos, uv, idx in subs:
            f.write(struct.pack("<ii", len(pos), len(idx)))
            for p in pos:
                f.write(struct.pack("<3f", *p))
            for t in uv:
                f.write(struct.pack("<2f", *t))
            f.write(struct.pack("<%di" % len(idx), *idx))
    return sum(len(s[0]) for s in subs)


def export_effect(out, eid):
    name, b = efxa.efxa_by_id(eid)
    if b is None:
        return None
    eff, a = efxa.parse_efxa(b)
    efx = [e for e in a["entries"] if e["tag"] == "efx"][0]["data"]
    fn = "ef_%03d.efx" % eid
    open(os.path.join(out, fn), "wb").write(efx)
    own = {e["name"].lower(): e for e in a["entries"] if e["tag"] == "tex"}
    com = None
    tex = []
    mips = []   # btx mip levels (header byte 0x12 + 1): the arcade samples the stored chain (MIN_MAG_MIP_LINEAR, efx_more NOTES 12)
    for k, t in enumerate(eff["textures"]):
        n = t["name"].lower()
        data = own[n]["data"] if n in own else None
        if data is None:
            com = com if com is not None else efxa.common_textures()
            data = com.get(n)
        if data is None:
            tex.append("")   # resolves nowhere (ef_023 tri_green / wing: never bound, FORMAT.md 3.5)
            mips.append(0)
            continue
        png = "ef_%03d_t%d.png" % (eid, k)
        efxa.btx_png(data, os.path.join(out, png))
        tex.append(png)
        mips.append(data[0x12] + 1)
    models = []
    seen = set()

    def walk(em):
        if em["renderer"] == 5 and em["model_name"] and em["model_name"] not in seen:
            seen.add(em["model_name"])
            h = efxa.name_hash(em["model_name"])
            ent = [e for e in a["entries"] if e["tag"] == "mdl" and e["hash"] == h]
            if ent:
                mf = "ef_%03d_%s.efm" % (eid, em["model_name"])
                nv = write_model(os.path.join(out, mf), ent[0]["data"])
                models.append({"name": em["model_name"], "file": mf})
                print("   model", em["model_name"], nv, "vertices")
            else:
                print("   model", em["model_name"], "NOT FOUND (filename hash)")
        for c in em["children"]:
            walk(c)
    for em in eff["emitters"]:
        walk(em)
    print("  ef_%03d %s: %d bytes, textures %s, models %s" % (eid, name, len(efx), tex, [m["name"] for m in models]))
    return {"id": eid, "file": fn, "tex": tex, "texMips": mips, "models": models}


def main(argv):
    if not argv:
        print(__doc__)
        return
    out = argv[0]
    if argv[1:] and os.path.exists(os.path.join(out, "efx.json")):
        sys.exit("series filter: %s already holds an efx.json, which this subset would replace (use a new folder)" % out)
    outfits = dress_records(set(argv[1:]))
    os.makedirs(out, exist_ok=True)
    ids = sorted({r["eff"] for o in outfits for r in o["off"] + o["con"]})
    effects, missing = [], []
    for eid in ids:
        e = export_effect(out, eid)
        if e is None:
            missing.append(eid)
        else:
            effects.append(e)
    for o in outfits:
        for r in o["off"] + o["con"]:
            if r["eff"] in missing:
                r["missing"] = True
    js = os.path.join(out, "efx.json")
    with open(js + ".part", "w", encoding="utf8") as f:
        json.dump({"v": 1, "effects": effects, "outfits": outfits}, f, indent=1)
    os.replace(js + ".part", js)
    print("efx.json: %d outfits, %d effects, not in ef.pac: %s" % (len(outfits), len(effects), missing))
    # install: the player reads ArcadeOutfits/_efx next to its exe (ArcEfx.DataDir); copy this folder's files there
    src = os.path.abspath(out).replace("/", "\\")
    with open(os.path.join(out, "INSTALL.txt"), "w", encoding="utf8") as f:
        f.write("Arcade costume effects data (efx_export.py). Install into the player (PowerShell):\n"
                "  $d = '<this repo>\\unity\\Build\\ArcadeOutfits\\_efx'\n"
                "  New-Item -ItemType Directory -Force $d | Out-Null\n"
                "  Copy-Item '%s\\*' $d -Exclude INSTALL.txt -Force\n"
                "Check: the player log shows '[ARCEFX] ...\\_efx\\efx.json: %d effects, %d outfits'.\n"
                "Remove: Remove-Item -Recurse $d (the effects are then off; -arcefx 0 turns them off without removing).\n"
                % (src, len(effects), len(outfits)))


if __name__ == "__main__":
    main(sys.argv[1:])
